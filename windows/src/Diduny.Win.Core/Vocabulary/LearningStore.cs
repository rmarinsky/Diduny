using System.Text.Json;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Time;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Vocabulary;

/// <summary>
/// The settings vocabulary learning reads and writes (Mac <c>SettingsStorage</c>: <c>typingLearnVocabulary</c>,
/// <c>speechVocabularyTerms</c>, <c>typingCustomReplaceRules</c>). The app passes <see cref="SettingsStore"/> through
/// <see cref="SettingsVocabularyLearningSettings"/>; tests pass a fake.
/// </summary>
public interface IVocabularyLearningSettings
{
    bool LearnVocabulary { get; }

    IReadOnlyList<string> SpeechVocabularyTerms { get; set; }

    IReadOnlyList<CustomAutoReplaceRule> CustomReplaceRules { get; set; }
}

/// <summary><see cref="IVocabularyLearningSettings"/> over the app settings file.</summary>
public sealed class SettingsVocabularyLearningSettings(SettingsStore settings) : IVocabularyLearningSettings
{
    public bool LearnVocabulary => settings.TypingLearnVocabulary;

    public IReadOnlyList<string> SpeechVocabularyTerms
    {
        get => settings.SpeechVocabularyTerms;
        set => settings.SpeechVocabularyTerms = value;
    }

    public IReadOnlyList<CustomAutoReplaceRule> CustomReplaceRules
    {
        get => settings.TypingCustomReplaceRules;
        set => settings.TypingCustomReplaceRules = value;
    }
}

// Port of: VocabularyStore (Diduny/Core/Vocabulary/VocabularyStore.swift)
/// <summary>
/// Words learned from typing for Vocabulary. The words themselves stay in <c>speechVocabularyTerms</c> and accepted
/// replacements in <c>typing.customReplaceRules</c>; this store keeps what those cannot hold
/// (<c>vocabulary_extras.json</c>) and the counters for words not on the list yet (<c>vocabulary_evidence.json</c>).
/// Neither file leaves the PC. Thread-safe: the typing worker observes, Convert reports from its task, the page and
/// Overview read on the UI thread (subscribe to <see cref="Changed"/> and marshal). Never logs a word.
/// </summary>
public sealed class VocabularyStore
{
    public const string ExtrasFileName = "vocabulary_extras.json";
    public const string EvidenceFileName = "vocabulary_evidence.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Lock gate = new();
    private readonly IVocabularyLearningSettings settings;
    private readonly string extrasPath;
    private readonly string evidencePath;
    private readonly IWallClock clock;
    private readonly Func<string, string?, bool> isKnownWord;
    private readonly Func<bool> isPrivateField;
    private readonly TimeZoneInfo? zone;
    private VocabularyExtras extras = new();
    private Dictionary<string, VocabularyCounter> counters = new(StringComparer.Ordinal);
    private int revision;

    /// <param name="settings">The learning switch, the word list and the replacement rules.</param>
    /// <param name="directory">The app data folder (<c>AppPaths.Root</c>).</param>
    /// <param name="clock">Now, for counters and dates.</param>
    /// <param name="isKnownWord">The speller knows the word in English, Ukrainian or the language it was typed in.</param>
    /// <param name="isPrivateField">The focused field is private (password, unreadable or nothing focused); see <see cref="PrivateField"/>.</param>
    /// <param name="zone">The calendar for day counting; the local zone when null.</param>
    public VocabularyStore(
        IVocabularyLearningSettings settings,
        string directory,
        IWallClock clock,
        Func<string, string?, bool> isKnownWord,
        Func<bool> isPrivateField,
        TimeZoneInfo? zone = null)
    {
        this.settings = settings;
        this.clock = clock;
        this.isKnownWord = isKnownWord;
        this.isPrivateField = isPrivateField;
        this.zone = zone;
        extrasPath = Path.Combine(directory, ExtrasFileName);
        evidencePath = Path.Combine(directory, EvidenceFileName);
        if (Read<VocabularyExtras>(extrasPath) is { } loaded)
        {
            extras = loaded;
        }

        // The word list is the truth; the side file only describes it.
        var keys = new HashSet<string>(settings.SpeechVocabularyTerms.Select(t => t.ToLowerInvariant()), StringComparer.Ordinal);
        extras.Meta = extras.Meta.Where(pair => keys.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        if (Read<Dictionary<string, VocabularyCounter>>(evidencePath) is { } counted)
        {
            counters = VocabularyRules.Pruned(counted, clock.UtcNow);
        }
    }

    /// <summary>The word list, the waiting items or the side file changed. Raised on the caller's thread, outside the lock.</summary>
    public event Action? Changed;

    /// <summary>Mac <c>focusedFieldIsPrivate</c> over the S3 focused-field reader: nothing focused, a password field or an
    /// unreadable field is private.</summary>
    public static Func<bool> PrivateField(IFocusedField field) => () => field.Snapshot() is not { } snapshot || snapshot.IsPrivate;

    public int PendingCount
    {
        get
        {
            lock (gate)
            {
                return extras.Pending.Count;
            }
        }
    }

    /// <summary>The waiting items, newest first.</summary>
    public IReadOnlyList<VocabularyPendingItem> Pending
    {
        get
        {
            lock (gate)
            {
                return [.. extras.Pending];
            }
        }
    }

    /// <summary>A copy of the side file, for tests and the page.</summary>
    public VocabularyExtras Extras
    {
        get
        {
            lock (gate)
            {
                return new VocabularyExtras
                {
                    Version = extras.Version,
                    Meta = new Dictionary<string, VocabularyWordMeta>(extras.Meta, StringComparer.Ordinal),
                    Pending = [.. extras.Pending],
                    Ignored = [.. extras.Ignored],
                    RemovedAuto = [.. extras.RemovedAuto],
                };
            }
        }
    }

    /// <summary>Changes whenever the word list or a rule list changed here, so the page can reload.</summary>
    public int Revision
    {
        get
        {
            lock (gate)
            {
                return revision;
            }
        }
    }

    public VocabularyWordMeta? Meta(string term)
    {
        lock (gate)
        {
            return extras.Meta.GetValueOrDefault(term.ToLowerInvariant());
        }
    }

    // MARK: Signals

    /// <summary>Nothing is learned while the switch is off or the focused field is private.</summary>
    private bool MayLearn => settings.LearnVocabulary && !isPrivateField();

    /// <summary>A word from the typing controller (<see cref="ITypingHostCalls.Observe"/>).</summary>
    public void Observe(TypingWordObservation observation)
    {
        if (!MayLearn)
        {
            return;
        }

        switch (observation)
        {
            case TypingWordObservation.Typed typed:
                LearnWord(typed.Word, VocabularySignal.Typed, typed.Language);
                break;
            case TypingWordObservation.Undone undone:
                // Never when the fix produced a real word: the user may simply have changed their mind.
                if (!isKnownWord(undone.Replacement, null))
                {
                    LearnWord(undone.Original, VocabularySignal.Undo, null);
                }

                break;
            default:
                break;
        }
    }

    /// <summary>Convert retyped a single token in the other layout. Three times gives a waiting replacement.</summary>
    public void ObserveManualSwitch(string from, string to)
    {
        from = from.Trim();
        to = to.Trim();
        if (from.Length == 0 || from.Any(char.IsWhiteSpace) || to.Any(char.IsWhiteSpace)
            || !VocabularyCandidate.IsCandidate(to) || !MayLearn)
        {
            return;
        }

        var raise = false;
        lock (gate)
        {
            var now = clock.UtcNow;
            var key = "switch:" + VocabularyRules.RuleKey(from, to);
            var counter = counters.GetValueOrDefault(key) ?? new VocabularyCounter { Spelling = from, Target = to, LastSeen = now };
            VocabularyRules.Count(counter, from, now, zone);
            counters[key] = counter;
            var decision = VocabularyRules.DecideReplacement(
                from, to, counter, [.. settings.CustomReplaceRules.Select(r => r.Source)], extras);
            if (decision is VocabularyDecision.Propose propose)
            {
                extras.Pending.Insert(0, new VocabularyPendingItem
                {
                    Kind = new VocabularyPendingKind.Replacement(from, to),
                    Evidence = propose.Evidence,
                    ProposedAt = now,
                });
                SaveExtras();
                raise = true;
            }

            SaveEvidence();
        }

        if (raise)
        {
            Changed?.Invoke();
        }
    }

    private void LearnWord(string raw, VocabularySignal signal, string? language)
    {
        if (!VocabularyCandidate.IsCandidate(raw))
        {
            return;
        }

        var word = TrimPunctuationAndWhitespace(raw);
        var raise = false;
        lock (gate)
        {
            var now = clock.UtcNow;
            var key = $"{SignalName(signal)}:{word.ToLowerInvariant()}";
            var counter = counters.GetValueOrDefault(key) ?? new VocabularyCounter { Spelling = word, LastSeen = now };
            VocabularyRules.Count(counter, word, now, zone);
            counters[key] = counter;

            // Ask the speller only once the count could matter.
            var isKnown = counter.Count >= VocabularyRules.StrongCount && isKnownWord(word, language);
            var terms = settings.SpeechVocabularyTerms;
            switch (VocabularyRules.DecideWord(word, signal, counter, terms, extras, isKnown))
            {
                case VocabularyDecision.AddAutomatically add:
                    settings.SpeechVocabularyTerms = [.. terms, word];
                    extras.Meta[word.ToLowerInvariant()] = new VocabularyWordMeta(VocabularyWordSource.AddedAutomatically, now, add.Evidence);
                    counters.Remove(key);
                    ChangedLocked();
                    raise = true;
                    break;
                case VocabularyDecision.Propose propose:
                    extras.Pending.Insert(0, new VocabularyPendingItem
                    {
                        Kind = new VocabularyPendingKind.Word(word),
                        Evidence = propose.Evidence,
                        ProposedAt = now,
                    });
                    ChangedLocked();
                    raise = true;
                    break;
                default:
                    break;
            }

            SaveEvidence();
        }

        if (raise)
        {
            Changed?.Invoke();
        }
    }

    // MARK: The page

    public void Accept(VocabularyPendingItem item)
    {
        lock (gate)
        {
            var now = clock.UtcNow;
            switch (item.Kind)
            {
                case VocabularyPendingKind.Word word:
                    var terms = settings.SpeechVocabularyTerms;
                    if (terms.Count >= SpeechUserContext.TermsLimit)
                    {
                        return;
                    }

                    if (!terms.Any(t => string.Equals(t, word.Text, StringComparison.OrdinalIgnoreCase)))
                    {
                        settings.SpeechVocabularyTerms = [.. terms, word.Text];
                    }

                    extras.Meta[word.Text.ToLowerInvariant()] = new VocabularyWordMeta(VocabularyWordSource.FromTyping, now, null);
                    break;
                case VocabularyPendingKind.Replacement rule:
                    settings.CustomReplaceRules =
                    [
                        new CustomAutoReplaceRule { Source = rule.From, Target = rule.To, CreatedAt = now, CreatedFromRecommendation = true },
                        .. settings.CustomReplaceRules,
                    ];
                    break;
                default:
                    break;
            }

            extras.Pending.RemoveAll(p => p.Id == item.Id);
            ChangedLocked();
        }

        Changed?.Invoke();
    }

    /// <summary>A word an agent accepted. Same list as the Add field on the page.</summary>
    /// <remarks>Mac returns English messages for the agent command center; Windows has no agents yet, so the result is a status.</remarks>
    public VocabularyAcceptResult AcceptWord(string raw)
    {
        var word = raw.Trim();
        if (word.Length == 0)
        {
            return VocabularyAcceptResult.Empty;
        }

        if (!VocabularyCandidate.IsCandidate(word))
        {
            return VocabularyAcceptResult.NotAWord;
        }

        lock (gate)
        {
            var terms = settings.SpeechVocabularyTerms;
            if (terms.Any(t => string.Equals(t, word, StringComparison.OrdinalIgnoreCase)))
            {
                return VocabularyAcceptResult.AlreadyThere;
            }

            if (terms.Count >= SpeechUserContext.TermsLimit)
            {
                return VocabularyAcceptResult.Full;
            }

            settings.SpeechVocabularyTerms = [.. terms, word];
            extras.Meta[word.ToLowerInvariant()] = new VocabularyWordMeta(VocabularyWordSource.FromTyping, clock.UtcNow, null);
            extras.Pending.RemoveAll(p => p.Kind is VocabularyPendingKind.Word pending && string.Equals(pending.Text, word, StringComparison.OrdinalIgnoreCase));
            ChangedLocked();
        }

        Changed?.Invoke();
        return VocabularyAcceptResult.Added;
    }

    /// <summary>A replacement an agent accepted. An existing rule for the same typed text is left alone.</summary>
    public VocabularyAcceptResult AcceptReplacement(string rawFrom, string rawTo)
    {
        var from = rawFrom.Trim();
        var to = rawTo.Trim();
        if (from.Length == 0 || to.Length == 0)
        {
            return VocabularyAcceptResult.Empty;
        }

        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            return VocabularyAcceptResult.SameSides;
        }

        lock (gate)
        {
            var rules = settings.CustomReplaceRules;
            if (rules.Any(r => string.Equals(r.Source, from, StringComparison.OrdinalIgnoreCase)))
            {
                return VocabularyAcceptResult.AlreadyThere;
            }

            settings.CustomReplaceRules = [new CustomAutoReplaceRule { Source = from, Target = to, CreatedAt = clock.UtcNow }, .. rules];
            extras.Pending.RemoveAll(p => p.Kind is VocabularyPendingKind.Replacement pending && string.Equals(pending.From, from, StringComparison.OrdinalIgnoreCase));
            ChangedLocked();
        }

        Changed?.Invoke();
        return VocabularyAcceptResult.Added;
    }

    /// <summary>A rule made from a row of Decisions. An existing rule for the same word is left alone.</summary>
    public void AddReplacement(string from, string to)
    {
        lock (gate)
        {
            var rules = settings.CustomReplaceRules;
            if (rules.Any(r => string.Equals(r.Source, from, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            settings.CustomReplaceRules = [new CustomAutoReplaceRule { Source = from, Target = to, CreatedAt = clock.UtcNow }, .. rules];
            ChangedLocked();
        }

        Changed?.Invoke();
    }

    public void Ignore(VocabularyPendingItem item)
    {
        lock (gate)
        {
            extras.Pending.RemoveAll(p => p.Id == item.Id);
            if (!extras.Ignored.Contains(item.IgnoreKey))
            {
                extras.Ignored.Add(item.IgnoreKey);
            }

            ChangedLocked();
        }

        Changed?.Invoke();
    }

    /// <summary>The page deleted a word. One added automatically is never added again.</summary>
    public void WordDeleted(string term)
    {
        lock (gate)
        {
            var key = term.ToLowerInvariant();
            if (extras.Meta.Remove(key, out var meta) && meta.Source == VocabularyWordSource.AddedAutomatically && !extras.RemovedAuto.Contains(key))
            {
                extras.RemovedAuto.Add(key);
            }

            ChangedLocked();
        }

        Changed?.Invoke();
    }

    public void DeleteReplacement(CustomAutoReplaceRule rule)
    {
        lock (gate)
        {
            settings.CustomReplaceRules = [.. settings.CustomReplaceRules.Where(r => r.Id != rule.Id)];
            ChangedLocked();
        }

        Changed?.Invoke();
    }

    /// <summary>"Add words I keep typing to Vocabulary" was turned off: every counter goes, with its file.</summary>
    public void ClearTypedEvidence()
    {
        lock (gate)
        {
            counters = new Dictionary<string, VocabularyCounter>(StringComparer.Ordinal);
            SaveEvidence();
        }
    }

    // MARK: Files

    /// <summary>Swift <c>trimmingCharacters(in: .punctuationCharacters.union(.whitespacesAndNewlines))</c>.</summary>
    private static string TrimPunctuationAndWhitespace(string text)
    {
        static bool Trimmed(char c) => char.IsPunctuation(c) || char.IsWhiteSpace(c);
        var start = 0;
        var end = text.Length;
        while (start < end && Trimmed(text[start]))
        {
            start++;
        }

        while (end > start && Trimmed(text[end - 1]))
        {
            end--;
        }

        return text[start..end];
    }

    private static string SignalName(VocabularySignal signal) => signal switch
    {
        VocabularySignal.Typed => "typed",
        VocabularySignal.Undo => "undo",
        _ => "manualSwitch",
    };

    private void ChangedLocked()
    {
        revision += 1;
        SaveExtras();
    }

    private void SaveExtras() => Write(extras, extrasPath);

    private void SaveEvidence()
    {
        counters = VocabularyRules.Pruned(counters, clock.UtcNow);
        if (counters.Count == 0)
        {
            try
            {
                File.Delete(evidencePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.App.Error($"[Vocabulary] could not delete the evidence file {Log.Error(ex)}");
            }
        }
        else
        {
            Write(counters, evidencePath);
        }
    }

    private static void Write<T>(T value, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(value, Json));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.App.Error($"[Vocabulary] could not save a side file {Log.Error(ex)}");
        }
    }

    /// <summary>P10 CLI: the side file, read-only, for <c>diduny typing review</c>.</summary>
    internal static VocabularyExtras? ReadExtras(string directory) => Read<VocabularyExtras>(Path.Combine(directory, ExtrasFileName));

    private static T? Read<T>(string path)
        where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Log.App.Warning($"[Vocabulary] could not read a side file {Log.Error(ex)}");
            return null;
        }
    }
}

/// <summary>What <see cref="VocabularyStore.AcceptWord"/> and <see cref="VocabularyStore.AcceptReplacement"/> did.</summary>
public enum VocabularyAcceptResult
{
    Added,
    AlreadyThere,
    Empty,
    NotAWord,
    SameSides,
    Full,
}

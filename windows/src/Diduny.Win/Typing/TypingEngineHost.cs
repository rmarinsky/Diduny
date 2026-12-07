using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Typing;
using Diduny.Win.Core.Typing.Papuga;
using Diduny.Win.Core.Typing.Papuga.Spelling;
using Diduny.Win.Native.Input;
using Diduny.Win.Native.Input.Typing;

namespace Diduny.Win.Typing;

// Port of: TypingEngineHost (Diduny/Core/Typing/TypingEngineHost.swift). Windows (spec 13 sections 2.1, 10, 14): no
// Accessibility permission and no standalone Papuga (0.2), so the engine runs while typing.enabled is on and the app's
// keyboard hook runs. The Convert pair belongs to the P2 gesture engine (Q82), so this host only records a conversion
// while it runs. The host calls of the Mac closures are ITypingHostCalls here.
/// <summary>
/// Runs the typing engine (fixes while typing) while <c>typing.enabled</c> is on. <see cref="Reconcile"/> is the only
/// place that starts or stops it. The engine is built on the first start, after the scorer and spelling data loaded
/// off the UI thread (spec 13 section 2.1: words typed before that are kept). Never logs typed text or app names.
/// </summary>
public sealed class TypingEngineHost : ITypingEngineStatus, ITypingHostCalls, IDisposable
{
    private readonly SettingsStore settings;
    private readonly string storageDirectory;
    private readonly Func<IHintPresenter?> hints;
    private readonly TypingDailyStatsStore stats;
    private readonly Action<TypingWordObservation>? observe;
    private readonly Lock gate = new();
    private TypingInputHost? input;
    private TypingControllerSink? sink;
    private bool inputStarted;
    private bool building;

    /// <summary>Set on the worker once built; read on the worker by the sink.</summary>
    private volatile TypingEngine? engine;
    private TypingEngineState state = TypingEngineState.Stopped;

    /// <param name="storageDirectory">The engine's <c>Typing\</c> folder (spec 13 section 15).</param>
    /// <param name="hints">The hint windows (S4 <c>TypingHintPresenter</c>), read when the engine is built.</param>
    /// <param name="stats">The Overview layout-fix counts (Mac <c>TypingDailyStatsStore.shared</c>).</param>
    /// <param name="observe">Vocabulary learning (S5 <c>VocabularyStore.Observe</c>), called on the typing worker.</param>
    public TypingEngineHost(
        SettingsStore settings,
        string storageDirectory,
        Func<IHintPresenter?> hints,
        TypingDailyStatsStore stats,
        Action<TypingWordObservation>? observe)
    {
        this.settings = settings;
        this.storageDirectory = storageDirectory;
        this.hints = hints;
        this.stats = stats;
        this.observe = observe;
        settings.Changed += key =>
        {
            if (SettingsStore.IsTypingEngineKey(key))
            {
                Reconcile();
            }
        };
    }

    public event Action? Changed;

    public TypingEngineState State
    {
        get
        {
            lock (gate)
            {
                return state;
            }
        }
    }

    public bool ElevatedAppInFront => sink?.ElevatedAppInFront ?? false;

    /// <summary>The focused field on the typing worker (S5 private-field check); null before the keyboard hook runs.</summary>
    public IFocusedField? FocusedField => input?.Field;

    /// <summary>The app's keyboard hook runs: the input side can start (Mac <c>activate</c>).</summary>
    public void Attach(KeyboardHook hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        lock (gate)
        {
            if (input is not null)
            {
                return;
            }

            input = new TypingInputHost(hook);
            sink = new TypingControllerSink(() => engine?.Controller, input.Worker);
            sink.ElevatedChanged += () => Changed?.Invoke();
        }

        Reconcile();
    }

    public void TryAgain() => Reconcile();

    public void Reconcile()
    {
        var changed = false;
        lock (gate)
        {
            var previous = state;
            ReconcileLocked();
            changed = previous != state;
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private void ReconcileLocked()
    {
        if (!settings.TypingEnabled)
        {
            StopLocked();
            return;
        }

        if (input is not { } host || sink is not { } s)
        {
            // The setting is on but the keyboard hook is not running (Mac: the event tap was refused).
            state = TypingEngineState.StartFailed;
            return;
        }

        // A running engine takes a changed "Keep the log for" here.
        if (engine is { } built)
        {
            host.Worker.Post(built.ApplyHistorySettings);
        }

        if (state == TypingEngineState.Running)
        {
            return;
        }

        if (!inputStarted)
        {
            inputStarted = true;
            host.Start(s);
        }
        else
        {
            host.Source.Enabled = true;
        }

        state = TypingEngineState.Running;
        if (engine is { } existing)
        {
            host.Worker.Post(() => existing.Start());
            Log.Typing.Info($"engine started");
        }
        else if (!building)
        {
            building = true;
            _ = BuildAsync(host);
        }
    }

    private void StopLocked()
    {
        if (state == TypingEngineState.Running && input is { } host)
        {
            host.Source.Enabled = false;
            if (engine is { } built)
            {
                host.Worker.Post(built.Stop);
            }

            Log.Typing.Info($"engine stopped");
        }

        state = TypingEngineState.Stopped;
    }

    /// <summary>Loads the scorer and the spelling data off the UI thread, then builds and starts the engine on the
    /// worker (spec 13 section 2.1, Q81: the load time is logged).</summary>
    private async Task BuildAsync(TypingInputHost host)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var current = settings.TypingSettings;
        HybridSpellChecker? checker = null;
        try
        {
            checker = await Task.Run(async () =>
            {
                NGramScorer.Prepare();
                HunspellSpellChecker.Shared.Prepare();
                var hybrid = HybridSpellChecker.Production(current.AutoFixAllowlist, current.CustomAutoReplaceRules);
                await hybrid.IndexLoad.ConfigureAwait(false);
                return hybrid;
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or UnauthorizedAccessException)
        {
            Log.Typing.Error($"engine data did not load {Log.Error(ex)}");
        }

        Log.Typing.Info($"engine data loaded in {watch.ElapsedMilliseconds} ms");
        if (checker is null)
        {
            lock (gate)
            {
                building = false;
                state = TypingEngineState.StartFailed;
            }

            Changed?.Invoke();
            return;
        }

        host.Worker.Post(() =>
        {
            var built = new TypingEngine(
                storageDirectory,
                () => settings.TypingSettings,
                host.Field,
                host.Writer,
                host.Layouts,
                hints(),
                () => sink?.ForegroundAppId(),
                id => sink?.BuiltInPolicy(id),
                host.Worker.Post,
                checker,
                new NGramScorer(),
                this,
                host.Clock,
                undoShortcut: () => settings.TypingUndoShortcut);
            bool run;
            lock (gate)
            {
                building = false;
                engine = built;
                run = state == TypingEngineState.Running;
            }

            if (run)
            {
                built.Start();
                Log.Typing.Info($"engine started");
            }
        });
    }

    /// <summary>Diduny changed the focused text itself (paste, copy, submit): the engine drops the word it was following.</summary>
    public void NoteExternalEdit()
    {
        if (State == TypingEngineState.Running && engine is { } built && input is { } host)
        {
            host.Worker.Post(built.NoteExternalEdit);
        }
    }

    /// <summary>The P2 Convert flow pasted a conversion (Q82): while the engine runs it records the manual switch, the
    /// stats and drops its buffer (Mac <c>finishLayoutConversion</c> without the switch and the hint, which the flow did).</summary>
    public void RecordLayoutConversion(LayoutConversionResult conversion)
    {
        if (State == TypingEngineState.Running && engine is { } built && input is { } host)
        {
            host.Worker.Post(() => built.RecordLayoutConversion(conversion));
        }
    }

    // Port of: VocabularyStore.systemSpellerKnows (Diduny/Core/Vocabulary/VocabularyStore.swift): the speller knows
    // the word in English, Ukrainian or the typed language. Windows: the bundled Hunspell (Q72); a language it does not
    // have is skipped, so it never reports every word as correct.
    public static bool SpellerKnows(string word, string? language)
    {
        var speller = HunspellSpellChecker.Shared;
        return new[] { "en", "uk", language }
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Where(speller.Supports)
            .Any(code => !speller.IsMisspelled(word, code));
    }

    // MARK: ITypingHostCalls (Mac TypingEngine closures). Called on the typing worker.

    public void SetTypingCadenceAverageGap(double gap) => settings.TypingCadenceAverageGap = gap;

    public void SetCustomAutoReplaceRules(IReadOnlyList<CustomAutoReplaceRule> rules) => settings.TypingCustomReplaceRules = rules;

    public void AddNeverFixWord(string rawWord) => settings.AddTypingNeverFixWord(rawWord);

    public void RemoveNeverFixWord(string rawWord) => settings.RemoveTypingNeverFixWord(rawWord);

    public void RecordReplacement(string text) => stats.RecordFix(text);

    public void ReverseReplacement(string text) => stats.ReverseFix(text);

    public void Observe(TypingWordObservation observation) => observe?.Invoke(observation);

    public void Dispose()
    {
        lock (gate)
        {
            StopLocked();
            input?.Dispose();
            input = null;
        }
    }
}

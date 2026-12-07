using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Core.Typing.Papuga.Spelling;
using Diduny.Win.Core.Typing;
using Diduny.Win.Core.Typing.Papuga;
using Diduny.Win.Core.Typing.Papuga.Data;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

/// <summary>
/// Fake Windows layouts for the Papuga tests, by KLID: the P2 <see cref="FakeLayouts"/> en-US and Ukrainian (Enhanced),
/// plus Russian, German and French tables written here (letters and the punctuation keys only, no dead keys).
/// </summary>
internal static class PapugaTestLayouts
{
    public const string EnId = "00000409";
    public const string UkId = "00020422";
    public const string RuId = "00000419";
    public const string DeId = "00000407";
    public const string FrId = "0000040C";

    // The scan codes of FakeLayouts, in its order: grave, 0x10-0x1B, 0x1E-0x28, 0x2B, 0x2C-0x35, space, 1, 2, 3.
    private static readonly ushort[] Codes =
        [0x29, .. Seq(0x10, 12), .. Seq(0x1E, 11), 0x2B, .. Seq(0x2C, 10), 0x39, 0x02, 0x03, 0x04];

    public static LayoutInfo En { get; } = new(EnId, "en", FakeLayouts.EnUs);

    public static LayoutInfo Uk { get; } = new(UkId, "uk", FakeLayouts.UkUa);

    public static LayoutInfo Ru { get; } = new(RuId, "ru", FromTables(
        "ёйцукенгшщзхъфывапролджэ\\ячсмитьбю. 123",
        "ЁЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭ/ЯЧСМИТЬБЮ, !\"№"));

    public static LayoutInfo De { get; } = new(DeId, "de", FromTables(
        "^qwertzuiopü+asdfghjklöä#yxcvbnm,.- 123",
        "°QWERTZUIOPÜ*ASDFGHJKLÖÄ'YXCVBNM;:_ !\"§"));

    public static LayoutInfo Fr { get; } = new(FrId, "fr", FromTables(
        "²azertyuiop^$qsdfghjklmù*wxcvbn,;:! &é\"",
        "²AZERTYUIOP¨£QSDFGHJKLM%µWXCVBN?./§ 123"));

    public static IReadOnlyList<LayoutInfo> All { get; } = [En, Uk, Ru, De, Fr];

    public static KeyboardLayoutMap? MapById(string id) => All.FirstOrDefault(l => l.Id == id)?.Map;

    public static PersonalLayoutModel NewModel() => new(MapById);

    private static KeyboardLayoutMap FromTables(string lower, string upper)
    {
        var lowerElements = lower.Select(c => c.ToString()).ToArray();
        var upperElements = upper.Select(c => c.ToString()).ToArray();
        return KeyboardLayoutMap.Build(
            Codes,
            stroke =>
            {
                var index = Array.IndexOf(Codes, stroke.ScanCode);
                return stroke.AltGr || index < 0 ? null : new KeyOutput(stroke.Shift ? upperElements[index] : lowerElements[index]);
            },
            (_, _) => null);
    }

    private static IEnumerable<ushort> Seq(int first, int count) => Enumerable.Range(first, count).Select(c => (ushort)c);
}

/// <summary>
/// The real inputs of the Mac corpus run: the Windows layout snapshots (S1 layout dump,
/// <c>shared/papuga/layouts/*.json</c>), the n-gram scorer over the bundled frequency lists and the hybrid spell checker
/// over the bundled SymSpell indexes and Hunspell (spec 13 sections 1.3, 4). Built once per test run.
/// </summary>
internal sealed class CorpusEnvironment
{
    public const string PendingReason = "the layout snapshots shared/papuga/layouts/*.json are missing";

    private static readonly Lazy<IReadOnlyList<(string Language, IReadOnlyList<(string Word, int Count)> Words)>> BaseLists = new(() =>
        [("uk", DictionaryBuilder.LoadBundledBase("uk")), ("en", DictionaryBuilder.LoadBundledBase("en"))]);

    private static readonly Lazy<HybridSpellChecker> SharedChecker = new(() => Checker(new Dictionary<string, IReadOnlyList<string>>()));

    private static readonly Lazy<CorpusEnvironment?> Shared = new(Create);

    private CorpusEnvironment(LayoutInfo en, LayoutInfo uk, ISpellCheckingClient spellChecker, ILanguageScorer scorer)
    {
        En = en;
        Uk = uk;
        SpellChecker = spellChecker;
        Scorer = scorer;
    }

    public LayoutInfo En { get; }

    public LayoutInfo Uk { get; }

    public ISpellCheckingClient SpellChecker { get; }

    public ILanguageScorer Scorer { get; }

    public AutoFixWordEvaluator Evaluator(PersonalLayoutModel? model = null) => new(SpellChecker, Scorer, model);

    /// <summary>The checker with extra learned-known words (Mac <c>HybridSpellChecker(indexes:learnedKnown:)</c>).</summary>
    public static ISpellCheckingClient? SpellCheckerWithLearned(IReadOnlyDictionary<string, IReadOnlyList<string>> learnedKnown) =>
        Checker(learnedKnown);

    public static CorpusEnvironment? TryCreate(out string reason)
    {
        var environment = Shared.Value;
        reason = environment is null ? PendingReason : string.Empty;
        return environment;
    }

    private static CorpusEnvironment? Create()
    {
        var enPath = SharedFiles.Path("papuga", "layouts", PapugaTestLayouts.EnId + ".json");
        var ukPath = SharedFiles.Path("papuga", "layouts", PapugaTestLayouts.UkId + ".json");
        if (!File.Exists(enPath) || !File.Exists(ukPath))
        {
            return null;
        }

        var en = LayoutSnapshot.Load(File.ReadAllText(enPath));
        var uk = LayoutSnapshot.Load(File.ReadAllText(ukPath));
        NGramScorer.Prepare();
        return new CorpusEnvironment(
            new LayoutInfo(PapugaTestLayouts.EnId, "en", en.Map),
            new LayoutInfo(PapugaTestLayouts.UkId, "uk", uk.Map),
            SharedChecker.Value,
            new NGramScorer());
    }

    // Port of: HybridSpellChecker.production with learnedKnown (the bundled en/uk frequency indexes plus the learned
    // words, over the Hunspell authority).
    private static HybridSpellChecker Checker(IReadOnlyDictionary<string, IReadOnlyList<string>> learnedKnown)
    {
        var baseLists = BaseLists.Value.ToDictionary(pair => pair.Language, pair => pair.Words, StringComparer.Ordinal);
        var learned = DictionaryBuilder.LearnedFrequencies(learnedKnown.SelectMany(pair => pair.Value.Select(word => (word, pair.Key))));
        var indexes = DictionaryBuilder.Build(baseLists, learned);
        return new HybridSpellChecker(
            indexes: indexes,
            learnedKnown: learnedKnown.ToDictionary(pair => pair.Key, pair => (IReadOnlySet<string>)pair.Value.ToHashSet(StringComparer.Ordinal)));
    }
}

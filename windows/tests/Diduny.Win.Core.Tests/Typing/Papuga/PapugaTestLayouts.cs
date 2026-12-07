using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Core.Typing.Papuga.Spelling;
using Diduny.Win.Core.Typing;
using Diduny.Win.Core.Typing.Papuga;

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
/// over Hunspell (spec 13 sections 1.3, 4). Until S1 is merged, <see cref="TryCreate"/> returns null and the tests that
/// need it skip at run time with the reason.
/// </summary>
internal sealed class CorpusEnvironment
{
    public const string PendingReason = "pending S1 (layout dump, NGramScorer, HybridSpellChecker)";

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

    /// <summary>The checker with extra learned-known words (Mac <c>HybridSpellChecker(indexes:learnedKnown:)</c>);
    /// null until S1.</summary>
    public static ISpellCheckingClient? SpellCheckerWithLearned(IReadOnlyDictionary<string, IReadOnlyList<string>> learnedKnown)
    {
        // S1 merge: build HybridSpellChecker over the bundled indexes with learnedKnown.
        _ = learnedKnown;
        return null;
    }

    public static CorpusEnvironment? TryCreate(out string reason)
    {
        var enPath = SharedFiles.Path("papuga", "layouts", PapugaTestLayouts.EnId + ".json");
        var ukPath = SharedFiles.Path("papuga", "layouts", PapugaTestLayouts.UkId + ".json");
        if (!File.Exists(enPath) || !File.Exists(ukPath))
        {
            reason = PendingReason;
            return null;
        }

        // S1 merge: load the two layout snapshots into KeyboardLayoutMap (S1's loader), then
        //   return new CorpusEnvironment(new LayoutInfo(EnId, "en", enMap), new LayoutInfo(UkId, "uk", ukMap),
        //       <HybridSpellChecker over the bundled en/uk indexes + Hunspell>, <NGramScorer>);
        reason = PendingReason;
        return null;
    }
}

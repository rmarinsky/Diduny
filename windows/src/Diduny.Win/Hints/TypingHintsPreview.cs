using System.Globalization;
using Diduny.Win.Core.Typing.Papuga;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Hints;

// Port of: TypingHintsUITestPreview (Diduny/Features/TypingHints/TypingHintsUITestPreview.swift)
/// <summary>
/// Dev and test builds: <c>--ui-testing-typing-hints=x,y</c> shows every typing hint with sample text, stacked
/// downwards from that screen point (physical pixels), and keeps them up for 10 minutes. The key gate is not touched.
/// For the parity captures against <c>typing.hint.1-4</c>.
/// </summary>
internal static class TypingHintsPreview
{
    public const string Argument = "--ui-testing-typing-hints";

    private static readonly List<TypingHintPresenter> Presenters = [];

    public static bool IsRequested(IEnumerable<string> args) => Value(args) is not null;

    public static void ShowIfRequested(IEnumerable<string> args, DispatcherQueue dispatcher, Localizer strings)
    {
        var parts = Value(args)?.Split(',')
            .Select(p => int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : (int?)null)
            .ToList();
        if (parts is not [{ } x, { } y])
        {
            return;
        }

        var hold = TimeSpan.FromMinutes(10);
        var actions = new TypingProposalActions(() => { }, () => { }, () => { }, () => { }, () => { });
        var rows = new List<Action<TypingHintPresenter>>
        {
            p => p.ShowFixToast(null, () => { }),
            p => p.ShowFixToast(null, null),
            p => p.ShowRecovery(TypingRecoveryHint.BringBackProposal, () => { }),
            p => p.ShowRecovery(TypingRecoveryHint.ApplyAgain, () => { }),
            p => p.ShowDeferredChip("ghbdsn", "привіт", hold, () => { }, () => { }, () => { }),
            p => p.ShowProposal(new TypingProposalHint(TypingProposalKind.Replacement, "ghbdsn", "привіт", CreatesRuleOnAcceptance: true), hold, actions),
            p => p.ShowProposal(new TypingProposalHint(TypingProposalKind.Correction, "recieve the adress", "receive the address", CreatesRuleOnAcceptance: false), hold, actions),
        };
        for (var index = 0; index < rows.Count; index++)
        {
            var presenter = new TypingHintPresenter(dispatcher, strings, () => true, _ => { }, hold, hold, hold) { FixedPoint = (x, y) };
            Presenters.Add(presenter);
            rows[index](presenter);
            y += index < 5 ? 56 : 150;
        }
    }

    private static string? Value(IEnumerable<string> args) =>
        args.FirstOrDefault(a => a.StartsWith(Argument + "=", StringComparison.Ordinal))?[(Argument.Length + 1)..];
}

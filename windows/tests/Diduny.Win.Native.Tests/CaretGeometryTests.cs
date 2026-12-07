using Diduny.Win.Native.Selection;

namespace Diduny.Win.Native.Tests;

/// <summary>Spec 10 section 19.6 harness: prints the caret of the window in front (Notepad, Word, RichEdit, VS Code,
/// Chrome). Explicit: focus the app, then run <c>dotnet test --filter CaretGeometryTests -- xUnit.Explicit=only</c>.</summary>
public sealed class CaretGeometryTests
{
    [Fact(Explicit = true)]
    public async Task Prints_the_caret_of_the_window_in_front()
    {
        await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        var caret = await Task.Run(new CaretGeometry().Caret, TestContext.Current.CancellationToken);
        var line = $"caret={caret?.ToString() ?? "none"} thread={CaretGeometry.ThreadCaret()?.ToString() ?? "none"}";
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "diduny-caret-probe.txt"), line);
        TestContext.Current.SendDiagnosticMessage(line);
    }
}

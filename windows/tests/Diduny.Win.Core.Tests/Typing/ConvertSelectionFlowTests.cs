using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Typing;

namespace Diduny.Win.Core.Tests.Typing;

/// <summary>Spec 02 sections 1.C and 2.3, DECISIONS v4 (layout check after 150 ms, one retry).</summary>
public sealed class ConvertSelectionFlowTests
{
    [Fact]
    public async Task Converts_pastes_switches_and_hints()
    {
        var ports = new FakePorts { Selection = new CapturedSelection("ghbdsn", 42), Current = "uk" };
        await new ConvertSelectionFlow(ports, NoDelay).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal([("привіт", 42u)], ports.Pasted);
        Assert.Equal(["uk"], ports.Requested);
        Assert.Equal(["acquire", "release", "swapped"], ports.Events.Where(e => e != "capture").ToArray());
        Assert.Equal(1, ports.Delays);
    }

    /// <summary>P8 (spec 13 section 10): the engine hook gets the conversion once, after the paste.</summary>
    [Fact]
    public async Task Reports_the_conversion_after_a_successful_paste()
    {
        var reported = new List<LayoutConversionResult>();
        var ports = new FakePorts { Selection = new CapturedSelection("ghbdsn", 42), Current = "en" };
        await new ConvertSelectionFlow(ports, NoDelay, reported.Add).RunAsync(TestContext.Current.CancellationToken);

        var conversion = Assert.Single(reported);
        Assert.Equal(new LayoutConversionResult("ghbdsn", "привіт", "en", "uk"), conversion);
    }

    [Fact]
    public async Task Reports_nothing_when_the_paste_fails_or_nothing_is_selected()
    {
        var reported = new List<LayoutConversionResult>();
        var failing = new FakePorts { Selection = new CapturedSelection("ghbdsn", 42), PasteSucceeds = false };
        await new ConvertSelectionFlow(failing, NoDelay, reported.Add).RunAsync(TestContext.Current.CancellationToken);
        var empty = new FakePorts { Selection = null };
        await new ConvertSelectionFlow(empty, NoDelay, reported.Add).RunAsync(TestContext.Current.CancellationToken);

        Assert.Empty(reported);
    }

    [Fact]
    public async Task Ukrainian_selection_converts_to_English_and_switches_to_English()
    {
        var ports = new FakePorts { Selection = new CapturedSelection("руддщ", 7), Current = "uk" };
        await new ConvertSelectionFlow(ports, NoDelay).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal([("hello", 7u)], ports.Pasted);
        Assert.Equal("en", ports.Current);
    }

    [Fact]
    public async Task No_selection_or_one_layout_does_nothing_visible()
    {
        var none = new FakePorts { Selection = null };
        await new ConvertSelectionFlow(none, NoDelay).RunAsync(TestContext.Current.CancellationToken);
        Assert.Empty(none.Pasted);
        Assert.DoesNotContain("swapped", none.Events);

        var single = new FakePorts { Selection = new CapturedSelection("ghbdsn", 1), Layouts = ["en"] };
        await new ConvertSelectionFlow(single, NoDelay).RunAsync(TestContext.Current.CancellationToken);
        Assert.Empty(single.Pasted);
        Assert.Empty(single.Requested);
        Assert.Contains("release", single.Events);
    }

    [Fact]
    public async Task Paste_error_stops_before_the_layout_switch()
    {
        var ports = new FakePorts { Selection = new CapturedSelection("ghbdsn", 1), PasteSucceeds = false };
        await new ConvertSelectionFlow(ports, NoDelay).RunAsync(TestContext.Current.CancellationToken);
        Assert.Empty(ports.Requested);
        Assert.DoesNotContain("swapped", ports.Events);
    }

    [Fact]
    public async Task Hint_off_switches_without_a_hint()
    {
        var ports = new FakePorts { Selection = new CapturedSelection("ghbdsn", 1), HintsEnabled = false };
        await new ConvertSelectionFlow(ports, NoDelay).RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal("uk", ports.Current);
        Assert.DoesNotContain("swapped", ports.Events);
    }

    [Fact]
    public async Task Rejected_switch_retries_once_then_shows_layout_not_switched()
    {
        var ports = new FakePorts { Selection = new CapturedSelection("ghbdsn", 1), RejectRequests = 2 };
        await new ConvertSelectionFlow(ports, NoDelay).RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["uk", "uk"], ports.Requested);
        Assert.Equal(2, ports.Delays);
        Assert.Contains("notSwitched", ports.Events);
        Assert.DoesNotContain("swapped", ports.Events);
    }

    [Fact]
    public async Task Switch_accepted_on_the_retry_shows_swapped()
    {
        var ports = new FakePorts { Selection = new CapturedSelection("ghbdsn", 1), RejectRequests = 1 };
        await new ConvertSelectionFlow(ports, NoDelay).RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["uk", "uk"], ports.Requested);
        Assert.Contains("swapped", ports.Events);
    }

    [Fact]
    public async Task A_second_run_while_one_runs_is_ignored()
    {
        var gate = new TaskCompletionSource();
        var ports = new FakePorts { Selection = new CapturedSelection("ghbdsn", 1), CaptureGate = gate.Task };
        var flow = new ConvertSelectionFlow(ports, NoDelay);
        var first = flow.RunAsync(TestContext.Current.CancellationToken);
        Assert.True(flow.IsRunning);
        await flow.RunAsync(TestContext.Current.CancellationToken);
        gate.SetResult();
        await first;
        Assert.Single(ports.Pasted);
    }

    [Fact]
    public void Settings_default_on_with_two_presses_and_the_hint_on()
    {
        var path = Path.Combine(Path.GetTempPath(), "diduny-typing-" + Guid.NewGuid().ToString("N"), "settings.json");
        try
        {
            var settings = SettingsStore.Load(path);
            Assert.True(settings.TypingConvertEnabled);
            Assert.Equal(2, settings.TypingConvertPressCount);
            Assert.True(settings.TypingUndoHintEnabled);

            settings.TypingConvertPressCount = 1;
            Assert.Equal(2, settings.TypingConvertPressCount);
            settings.TypingConvertPressCount = 3;
            Assert.Equal(3, settings.TypingConvertPressCount);
            settings.TypingConvertPressCount = 9;
            Assert.Equal(3, settings.TypingConvertPressCount);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    private static Task NoDelay(TimeSpan delay, CancellationToken token)
    {
        Assert.Equal(ConvertSelectionFlow.LayoutCheckDelay, delay);
        return Task.CompletedTask;
    }

    private sealed class FakePorts : IConvertSelectionPorts
    {
        public CapturedSelection? Selection { get; init; }

        public Task? CaptureGate { get; init; }

        public IReadOnlyList<string> Layouts { get; init; } = ["en", "uk"];

        public string Current { get; set; } = "en";

        public bool PasteSucceeds { get; init; } = true;

        public int RejectRequests { get; set; }

        public bool HintsEnabled { get; init; } = true;

        public List<string> Events { get; } = [];

        public List<(string Text, uint Pid)> Pasted { get; } = [];

        public List<string> Requested { get; } = [];

        public int Delays => Requested.Count;

        public Task<IDisposable> AcquireClipboardAsync(CancellationToken cancellationToken)
        {
            Events.Add("acquire");
            return Task.FromResult<IDisposable>(new Release(Events));
        }

        public async Task<CapturedSelection?> CaptureSelectionAsync(CancellationToken cancellationToken)
        {
            Events.Add("capture");
            if (CaptureGate is not null)
            {
                await CaptureGate;
            }

            return Selection;
        }

        public Task<bool> ReplaceSelectionAsync(string text, uint processId, CancellationToken cancellationToken)
        {
            Pasted.Add((text, processId));
            return Task.FromResult(PasteSucceeds);
        }

        public IReadOnlyList<string> OrderedLayouts() => Layouts;

        public string CurrentLayout() => Current;

        public KeyboardLayoutMap? Map(string layoutId) => FakeLayouts.ById.GetValueOrDefault(layoutId);

        public void RequestLayout(string layoutId)
        {
            Requested.Add(layoutId);
            if (RejectRequests > 0)
            {
                RejectRequests--;
                return;
            }

            Current = layoutId;
        }

        public void ShowSwapped() => Events.Add("swapped");

        public void ShowLayoutNotSwitched() => Events.Add("notSwitched");

        private sealed class Release(List<string> events) : IDisposable
        {
            public void Dispose() => events.Add("release");
        }
    }
}

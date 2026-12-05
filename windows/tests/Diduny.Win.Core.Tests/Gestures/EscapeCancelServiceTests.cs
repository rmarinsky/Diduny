using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Gestures;

// Port of: EscapeCancelServiceTests (DidunyTests/EscapeCancelServiceTests.swift)
// Cancel recording: 1x 2x 3x, switch (test-plan T5-CA-*), on a manual scheduler. The Mac service reads its
// settings itself; the Windows EscapeCancelCounter gets them as properties (Enabled, RequiredPressCount,
// SaveAudio), and the hook calls HandleEscape for each Esc key-down.
//
// Not ported:
// - unsetShortcutIsEsc, anyStoredKey (T5-CA-03), escDoesNotCancelWhenAnotherKeyIsStored: matching the stored
//   cancel shortcut against key events is the hook's job (Diduny.Win.Native), not the counter's.
// - repeatHintNamesStoredKey (T5-CA-06), repeatHintDefaultsToEsc: the localized hint text is UI, not ported to Core.
// The "source.isActive" checks of T5-CA-08 read EscapeCancelCounter.IsActive instead.
public sealed class EscapeCancelServiceTests : IDisposable
{
    private readonly ManualScheduler scheduler = new();
    private readonly ShortcutCaptureSession session = new();
    private readonly EscapeCancelCounter sut;
    private readonly string settingsDirectory = Path.Combine(Path.GetTempPath(), "EscapeCancelServiceTests." + Guid.NewGuid().ToString("N"));

    public EscapeCancelServiceTests()
    {
        sut = new EscapeCancelCounter(scheduler, session)
        {
            Enabled = true,
            RequiredPressCount = 2,
        };
    }

    public void Dispose()
    {
        if (Directory.Exists(settingsDirectory))
        {
            Directory.Delete(settingsDirectory, recursive: true);
        }
    }

    // T5-CA-01 existing press logic, kept

    [Fact]
    public void DoublePressTriggersCancel()
    {
        var cancelled = false;
        sut.OnCancel = _ => cancelled = true;

        const double t0 = 100;
        sut.ProcessEscapePress(t0);
        Assert.False(cancelled);

        sut.ProcessEscapePress(t0 + 0.3);
        Assert.True(cancelled);
    }

    [Fact]
    public void PressesOutsideThresholdDoNotCancel()
    {
        var cancelled = false;
        sut.OnCancel = _ => cancelled = true;

        const double t0 = 100;
        sut.ProcessEscapePress(t0);
        sut.ProcessEscapePress(t0 + 2.0);

        Assert.False(cancelled);
    }

    [Fact]
    public void TriplePressCancel()
    {
        sut.RequiredPressCount = 3;
        var cancelled = false;
        sut.OnCancel = _ => cancelled = true;

        const double t0 = 100;
        sut.ProcessEscapePress(t0);
        Assert.False(cancelled);

        sut.ProcessEscapePress(t0 + 0.3);
        Assert.False(cancelled);

        sut.ProcessEscapePress(t0 + 0.6);
        Assert.True(cancelled);
    }

    [Fact]
    public void ProgressCallbackCounts()
    {
        sut.RequiredPressCount = 3;
        var progressCalls = new List<(int Current, int Required)>();
        sut.OnProgress = (current, required) => progressCalls.Add((current, required));

        const double t0 = 100;
        sut.ProcessEscapePress(t0);
        sut.ProcessEscapePress(t0 + 0.3);

        Assert.Equal([(1, 3), (2, 3)], progressCalls);
    }

    [Fact]
    public void ProgressDoesNotFireOnFinalPress()
    {
        var progressCount = 0;
        var cancelled = false;
        sut.OnProgress = (_, _) => progressCount++;
        sut.OnCancel = _ => cancelled = true;

        const double t0 = 100;
        sut.ProcessEscapePress(t0);
        sut.ProcessEscapePress(t0 + 0.3);

        Assert.Equal(1, progressCount);
        Assert.True(cancelled);
    }

    [Fact]
    public void ThresholdBoundaryInclusive()
    {
        var cancelled = false;
        sut.OnCancel = _ => cancelled = true;

        sut.ProcessEscapePress(0);
        sut.ProcessEscapePress(1.5);

        Assert.True(cancelled);
    }

    [Fact]
    public void ThresholdBoundaryExclusive()
    {
        var cancelled = false;
        sut.OnCancel = _ => cancelled = true;

        sut.ProcessEscapePress(0);
        sut.ProcessEscapePress(1.501);

        Assert.False(cancelled);
    }

    [Fact]
    public void CountResetsAfterGap()
    {
        sut.RequiredPressCount = 3;
        var cancelled = false;
        sut.OnCancel = _ => cancelled = true;

        const double t0 = 100;
        sut.ProcessEscapePress(t0);
        sut.ProcessEscapePress(t0 + 0.5);
        sut.ProcessEscapePress(t0 + 3.0);

        Assert.False(cancelled); // Count should have reset after gap, so 3rd press starts over at 1.
    }

    // Keys from the hook

    [Fact]
    public void T5_CA_02_SinglePressCancels()
    {
        sut.RequiredPressCount = 1;
        int cancels = 0, progress = 0;
        sut.OnCancel = _ => cancels++;
        sut.OnProgress = (_, _) => progress++;
        sut.Activate();

        sut.HandleEscape(scheduler.Now);
        Assert.Equal(1, cancels);
        Assert.Equal(0, progress);
    }

    [Fact]
    public void T5_CA_04_SwitchOff()
    {
        sut.Enabled = false;
        var cancels = 0;
        sut.OnCancel = _ => cancels++;
        sut.Activate();

        sut.HandleEscape(scheduler.Now);
        sut.HandleEscape(scheduler.Now);
        Assert.Equal(0, cancels);

        sut.Enabled = true;
        sut.HandleEscape(scheduler.Now);
        Assert.Equal(0, cancels); // Presses made while off do not count.
    }

    [Fact]
    public void T5_CA_05_TimeoutResetsWithoutARealSleep()
    {
        sut.RequiredPressCount = 3;
        var cancels = 0;
        sut.OnCancel = _ => cancels++;
        sut.Activate();

        sut.HandleEscape(scheduler.Now);
        Assert.Equal(1, scheduler.PendingCount);
        scheduler.Advance(1.6);
        Assert.Equal(0, scheduler.PendingCount);
        sut.HandleEscape(scheduler.Now);
        sut.HandleEscape(scheduler.Now);
        Assert.Equal(0, cancels);
    }

    [Fact]
    public void T5_CA_07_KeepAudioReachesCancel()
    {
        sut.RequiredPressCount = 1;
        var received = new List<bool>();
        sut.OnCancel = received.Add;
        sut.Activate();

        sut.HandleEscape(scheduler.Now);
        sut.SaveAudio = false;
        sut.HandleEscape(scheduler.Now);
        Assert.Equal([true, false], received); // Unset reads keep; the value is read at the cancel.
    }

    [Fact]
    public void T5_CA_07_SaveAudioSettingDefaultsToKeep()
    {
        var settings = SettingsStore.Load(Path.Combine(settingsDirectory, "settings.json"));
        Assert.True(settings.EscapeCancelSaveAudio);
    }

    [Fact]
    public void T5_CA_08_OnlyWhileActivated()
    {
        var cancels = 0;
        sut.OnCancel = _ => cancels++;
        sut.HandleEscape(scheduler.Now);
        sut.HandleEscape(scheduler.Now);
        Assert.Equal(0, cancels);
        Assert.False(sut.IsActive);

        sut.Activate();
        Assert.True(sut.IsActive);
        sut.Deactivate();
        Assert.False(sut.IsActive);
    }

    [Fact]
    public void T5_CA_09_CountRange()
    {
        // Out of range falls back to 3 (the Swift test name says 2; its assertions and the code say 3).
        var settings = SettingsStore.Load(Path.Combine(settingsDirectory, "settings.json"));
        settings.Set(SettingsStore.Keys.EscapeCancelPressCount, 0);
        Assert.Equal(3, settings.EscapeCancelPressCount);
        settings.Set(SettingsStore.Keys.EscapeCancelPressCount, 4);
        Assert.Equal(3, settings.EscapeCancelPressCount);
        for (var count = 1; count <= 3; count++)
        {
            settings.EscapeCancelPressCount = count;
            Assert.Equal(count, settings.EscapeCancelPressCount);
        }
    }

    [Fact]
    public void IgnoredDuringCapture()
    {
        sut.RequiredPressCount = 1;
        var cancels = 0;
        sut.OnCancel = _ => cancels++;
        sut.Activate();

        session.Begin();
        sut.HandleEscape(scheduler.Now);
        Assert.Equal(0, cancels);
        session.End();
        sut.HandleEscape(scheduler.Now);
        Assert.Equal(1, cancels);
    }
}

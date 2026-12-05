using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Gestures;

// Port of: PushToTalkServiceTests (DidunyTests/PushToTalkServiceTests.swift)
// Push-to-talk on a manual scheduler: no real sleeps (test-plan T5-PT-*). The Mac key source (flagsChanged
// with device masks) is replaced by HandleKey(key, isDown, time, familiesDown) as the keyboard hook calls it;
// "source.isActive" reads PushToTalkGesture.IsMonitoring. Mac Option -> Windows Alt, Command -> Ctrl.
//
// Not ported:
// - capsLockAlternates (T5-PT-14): Windows has no Caps Lock push-to-talk key (ModifierKey has none).
// - reservedKeysFollowPushToTalk (T5-PT-19): SettingsStorage.inplaceTranslationReservedKeys and
//   inplaceTranslationActive are not ported to Core yet.
// Changed for Windows:
// - settingsClampHoldStartDelayRange, configuratorAppliesSettings (T5-PT-17): Windows has no
//   translationPushToTalkHoldStartDelaySeconds and translation hold is always off (DECISIONS v4: an 8 s Shift
//   hold opens the Filter Keys prompt), so the translation config is Hold false, HoldDelay 1.0.
public sealed class PushToTalkServiceTests : IDisposable
{
    private readonly ManualScheduler scheduler = new();
    private readonly ShortcutCaptureSession session = new();
    private readonly string settingsDirectory = Path.Combine(Path.GetTempPath(), "PushToTalkServiceTests." + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(settingsDirectory))
        {
            Directory.Delete(settingsDirectory, recursive: true);
        }
    }

    private SettingsStore LoadSettings() => SettingsStore.Load(Path.Combine(settingsDirectory, "settings.json"));

    private PushToTalkGesture MakeService(
        ModifierKey key = ModifierKey.RightShift,
        bool hold = true,
        bool toggle = false,
        int tapCount = 2,
        double delay = 0.5) => new(scheduler, session)
        {
            SelectedKey = key,
            HoldModeEnabled = hold,
            ToggleModeEnabled = toggle,
            ToggleTapCount = tapCount,
            HoldStartDelaySeconds = delay,
        };

    /// <summary>Start() and wait out the 0.5 s cooldown.</summary>
    private void StartReady(PushToTalkGesture sut)
    {
        sut.Start();
        scheduler.Advance(0.5);
    }

    private static void RightShift(PushToTalkGesture sut, bool down, double t) =>
        sut.HandleKey(ModifierKey.RightShift, down, t, down ? ModifierFamilies.Shift : ModifierFamilies.None);

    private static void Tap(PushToTalkGesture sut, double t)
    {
        RightShift(sut, down: true, t);
        RightShift(sut, down: false, t + 0.05);
    }

    // Ported cases (kept)

    [Fact]
    public void ShortHoldBeforeThresholdDoesNotStart()
    {
        var sut = MakeService();
        int starts = 0, stops = 0;
        sut.OnKeyDown = () => starts++;
        sut.OnKeyUp = () => stops++;

        sut.ProcessModifierKeyEvent(isPressed: true, eventTime: 0);
        scheduler.Advance(0.2);
        sut.ProcessModifierKeyEvent(isPressed: false, eventTime: 0.2);
        scheduler.Advance(0.35);

        Assert.Equal(0, starts);
        Assert.Equal(0, stops);
    }

    [Fact]
    public void HoldPastThresholdStartsAndReleaseStops()
    {
        var sut = MakeService();
        int starts = 0, stops = 0;
        sut.OnKeyDown = () => starts++;
        sut.OnKeyUp = () => stops++;

        sut.ProcessModifierKeyEvent(isPressed: true, eventTime: 0);
        scheduler.Advance(0.55);
        Assert.Equal(1, starts);
        Assert.Equal(0, stops);

        sut.ProcessModifierKeyEvent(isPressed: false, eventTime: 0.55);
        scheduler.Advance(0.05);
        Assert.Equal(1, starts);
        Assert.Equal(1, stops);
    }

    [Fact]
    public void ResetHandsFreeModeDuringActiveHoldPreservesReleaseStop()
    {
        var sut = MakeService();
        int starts = 0, stops = 0;
        sut.OnKeyDown = () => starts++;
        sut.OnKeyUp = () => stops++;

        sut.ProcessModifierKeyEvent(isPressed: true, eventTime: 0);
        scheduler.Advance(0.55);
        sut.ResetHandsFreeMode();
        sut.ProcessModifierKeyEvent(isPressed: false, eventTime: 0.6);

        Assert.Equal(1, starts);
        Assert.Equal(1, stops);
    }

    [Fact]
    public void HandsFreeToggleIgnoresHoldDelay()
    {
        var sut = MakeService(hold: false, toggle: true, tapCount: 2, delay: 1.0);
        int toggles = 0, starts = 0;
        sut.OnToggle = () => toggles++;
        sut.OnKeyDown = () => starts++;

        sut.ProcessModifierKeyEvent(isPressed: true, eventTime: 0);
        sut.ProcessModifierKeyEvent(isPressed: false, eventTime: 0.05);
        sut.ProcessModifierKeyEvent(isPressed: true, eventTime: 0.1);
        // Windows: the last tap fires on its clean release (DECISIONS v4).
        sut.ProcessModifierKeyEvent(isPressed: false, eventTime: 0.15);
        scheduler.Advance(2);

        Assert.Equal(1, toggles);
        Assert.Equal(0, starts);
    }

    [Fact]
    public void T5_PT_13_HoldAndToggleModesCanBeEnabledTogether()
    {
        var sut = MakeService(hold: true, toggle: true, tapCount: 2, delay: 0.5);
        int starts = 0, stops = 0, toggles = 0;
        sut.OnKeyDown = () => starts++;
        sut.OnKeyUp = () => stops++;
        sut.OnToggle = () => toggles++;

        sut.ProcessModifierKeyEvent(isPressed: true, eventTime: 0);
        sut.ProcessModifierKeyEvent(isPressed: false, eventTime: 0.05);
        sut.ProcessModifierKeyEvent(isPressed: true, eventTime: 0.1);
        sut.ProcessModifierKeyEvent(isPressed: false, eventTime: 0.15);
        scheduler.Advance(0.15);
        Assert.Equal(1, toggles);
        Assert.Equal(0, starts);
        Assert.Equal(0, stops);

        // A hold while hands-free does not start a second recording.
        sut.ProcessModifierKeyEvent(isPressed: true, eventTime: 0.5);
        scheduler.Advance(0.6);
        sut.ProcessModifierKeyEvent(isPressed: false, eventTime: 0.9);
        Assert.Equal(0, starts);

        sut.ProcessModifierKeyEvent(isPressed: true, eventTime: 1.0);
        sut.ProcessModifierKeyEvent(isPressed: false, eventTime: 1.05);
        sut.ProcessModifierKeyEvent(isPressed: true, eventTime: 1.1);
        sut.ProcessModifierKeyEvent(isPressed: false, eventTime: 1.15);
        scheduler.Advance(0.15);
        Assert.Equal(2, toggles);
        Assert.Equal(0, starts);

        sut.ProcessModifierKeyEvent(isPressed: true, eventTime: 2.0);
        scheduler.Advance(0.55);
        sut.ProcessModifierKeyEvent(isPressed: false, eventTime: 2.6);
        Assert.Equal(1, starts);
        Assert.Equal(1, stops);
    }

    [Fact]
    public void SettingsClampHoldStartDelayRange()
    {
        var settings = LoadSettings();
        settings.PushToTalkHoldStartDelaySeconds = 0.05;
        Assert.Equal(0.5, settings.PushToTalkHoldStartDelaySeconds);

        settings.PushToTalkHoldStartDelaySeconds = 2.5;
        Assert.Equal(2.0, settings.PushToTalkHoldStartDelaySeconds);

        // Mac: translationPushToTalkHoldStartDelaySeconds 0.55 reads 0.6. Windows has no such setting; the same
        // rounding is checked on the dictation value.
        settings.PushToTalkHoldStartDelaySeconds = 0.55;
        Assert.Equal(0.6, settings.PushToTalkHoldStartDelaySeconds);
    }

    // Events from the key source

    [Fact]
    public void T5_PT_01_CooldownIgnoresEarlyEvents()
    {
        var sut = MakeService(hold: false, toggle: true);
        var toggles = 0;
        sut.OnToggle = () => toggles++;

        sut.Start();
        Tap(sut, 0.1);
        Tap(sut, 0.2);
        scheduler.AdvanceTo(0.49);
        Tap(sut, 0.3);
        Tap(sut, 0.4);
        Assert.Equal(0, toggles);

        scheduler.AdvanceTo(0.5);
        Tap(sut, 0.6);
        Tap(sut, 0.7);
        Assert.Equal(1, toggles);
    }

    [Fact]
    public void T5_PT_02_OtherKeysIgnored()
    {
        var sut = MakeService(hold: false, toggle: true);
        var toggles = 0;
        sut.OnToggle = () => toggles++;
        StartReady(sut);

        foreach (var t in new[] { 1.0, 1.1, 1.2 })
        {
            sut.HandleKey(ModifierKey.LeftShift, true, t, ModifierFamilies.Shift);
            sut.HandleKey(ModifierKey.LeftShift, false, t + 0.05, ModifierFamilies.None);
        }

        Assert.Equal(0, toggles);
    }

    [Fact]
    public void T5_PT_03_SideDecidesKeyUpWhileTheOtherSideIsHeld()
    {
        var sut = MakeService(hold: true, delay: 0.5);
        int starts = 0, stops = 0;
        sut.OnKeyDown = () => starts++;
        sut.OnKeyUp = () => stops++;
        StartReady(sut);

        sut.HandleKey(ModifierKey.LeftShift, true, 1.0, ModifierFamilies.Shift);
        sut.HandleKey(ModifierKey.RightShift, true, 1.1, ModifierFamilies.Shift);
        scheduler.Advance(0.5);
        Assert.Equal(1, starts);

        // Right Shift goes up while Left Shift is still down: the Shift family is still down.
        sut.HandleKey(ModifierKey.RightShift, false, 1.7, ModifierFamilies.Shift);
        Assert.Equal(1, stops);
    }

    [Fact]
    public void T5_PT_04_DoubleTapStartsAndStops()
    {
        var sut = MakeService(hold: false, toggle: true);
        var toggles = 0;
        sut.OnToggle = () => toggles++;
        StartReady(sut);

        Tap(sut, 1.0);
        Tap(sut, 1.1);
        Assert.Equal(1, toggles);
        Assert.True(sut.IsHandsFreeMode);

        Tap(sut, 3.0);
        Tap(sut, 3.1);
        Assert.Equal(2, toggles);
        Assert.False(sut.IsHandsFreeMode);
    }

    [Fact]
    public void T5_PT_05_TapWindowIs300MsStrict()
    {
        var first = MakeService(hold: false, toggle: true);
        var firstToggles = 0;
        first.OnToggle = () => firstToggles++;
        first.ProcessModifierKeyEvent(isPressed: true, eventTime: 1.0);
        first.ProcessModifierKeyEvent(isPressed: false, eventTime: 1.05);
        first.ProcessModifierKeyEvent(isPressed: true, eventTime: 1.299);
        // Windows: the last tap fires on its clean release (DECISIONS v4).
        Assert.Equal(0, firstToggles);
        first.ProcessModifierKeyEvent(isPressed: false, eventTime: 1.35);
        Assert.Equal(1, firstToggles);

        var second = MakeService(hold: false, toggle: true);
        var secondToggles = 0;
        second.OnToggle = () => secondToggles++;
        second.ProcessModifierKeyEvent(isPressed: true, eventTime: 1.0);
        second.ProcessModifierKeyEvent(isPressed: false, eventTime: 1.05);
        second.ProcessModifierKeyEvent(isPressed: true, eventTime: 1.300);
        second.ProcessModifierKeyEvent(isPressed: false, eventTime: 1.35);
        Assert.Equal(0, secondToggles);
    }

    [Fact]
    public void T5_PT_06_TripleTap()
    {
        var sut = MakeService(hold: false, toggle: true, tapCount: 3);
        var toggles = 0;
        sut.OnToggle = () => toggles++;
        StartReady(sut);

        Tap(sut, 1.0);
        Tap(sut, 1.1);
        Assert.Equal(0, toggles);

        Tap(sut, 3.0);
        Tap(sut, 3.1);
        Tap(sut, 3.2);
        Assert.Equal(1, toggles);
    }

    [Fact]
    public void T5_PT_07_TapOffQuickTapsNeverToggle()
    {
        var sut = MakeService(hold: true, toggle: false);
        var toggles = 0;
        sut.OnToggle = () => toggles++;
        StartReady(sut);

        for (var i = 0; i < 6; i++)
        {
            Tap(sut, 1.0 + (i * 0.1));
        }

        Assert.Equal(0, toggles);
    }

    [Fact]
    public void T5_PT_08_TapCountClamps()
    {
        // 1 acts as 2, 5 acts as 3.
        var low = MakeService(hold: false, toggle: true, tapCount: 1);
        var lowToggles = 0;
        low.OnToggle = () => lowToggles++;
        low.ProcessModifierKeyEvent(isPressed: true, eventTime: 1.0);
        low.ProcessModifierKeyEvent(isPressed: false, eventTime: 1.05);
        Assert.Equal(0, lowToggles);
        low.ProcessModifierKeyEvent(isPressed: true, eventTime: 1.1);
        // Windows: the last tap fires on its clean release (DECISIONS v4).
        low.ProcessModifierKeyEvent(isPressed: false, eventTime: 1.15);
        Assert.Equal(1, lowToggles);

        var high = MakeService(hold: false, toggle: true, tapCount: 5);
        var highToggles = 0;
        high.OnToggle = () => highToggles++;
        double[] times = [1.0, 1.1, 1.2];
        for (var i = 0; i < times.Length; i++)
        {
            high.ProcessModifierKeyEvent(isPressed: true, eventTime: times[i]);
            high.ProcessModifierKeyEvent(isPressed: false, eventTime: times[i] + 0.05);
            Assert.Equal(i == 2 ? 1 : 0, highToggles);
        }
    }

    [Fact]
    public void T5_PT_09_HoldStartsAtDelay()
    {
        var sut = MakeService(hold: true, delay: 1.2);
        int starts = 0, stops = 0;
        sut.OnKeyDown = () => starts++;
        sut.OnKeyUp = () => stops++;
        StartReady(sut);

        RightShift(sut, down: true, 1.0);
        scheduler.Advance(1.19);
        Assert.Equal(0, starts);
        scheduler.Advance(0.01);
        Assert.Equal(1, starts);
        RightShift(sut, down: false, 2.5);
        Assert.Equal(1, stops);
    }

    [Fact]
    public void T5_PT_10_ReleaseBeforeDelayCancels()
    {
        var sut = MakeService(hold: true, delay: 1.2);
        int starts = 0, stops = 0;
        sut.OnKeyDown = () => starts++;
        sut.OnKeyUp = () => stops++;
        StartReady(sut);

        RightShift(sut, down: true, 1.0);
        scheduler.Advance(0.5);
        RightShift(sut, down: false, 1.5);
        scheduler.Advance(2);
        Assert.Equal(0, starts);
        Assert.Equal(0, stops);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.2)]
    [InlineData(2.0)]
    public void T5_PT_11_HoldDelayValuesStartAtTheirDelay(double delay)
    {
        var sut = MakeService(hold: true, delay: delay);
        var starts = 0;
        sut.OnKeyDown = () => starts++;
        sut.ProcessModifierKeyEvent(isPressed: true, eventTime: 0);
        scheduler.Advance(delay - 0.01);
        Assert.Equal(0, starts);
        scheduler.Advance(0.01);
        Assert.Equal(1, starts);
    }

    [Theory]
    [InlineData(0.4, 0.5)]
    [InlineData(2.5, 2.0)]
    [InlineData(1.23, 1.2)]
    [InlineData(double.NaN, 1.0)]
    public void T5_PT_11_HoldDelayClamping(double input, double expected)
    {
        var sut = MakeService();
        var settings = LoadSettings();
        sut.HoldStartDelaySeconds = input;
        Assert.Equal(expected, sut.HoldStartDelaySeconds);
        settings.PushToTalkHoldStartDelaySeconds = input;
        Assert.Equal(expected, settings.PushToTalkHoldStartDelaySeconds);
    }

    [Fact]
    public void T5_PT_12_HoldOffAndTapOffNeverStartAndDoNotMonitor()
    {
        var sut = MakeService(hold: false, toggle: false);
        var starts = 0;
        sut.OnKeyDown = () => starts++;
        sut.Start();
        Assert.False(sut.IsMonitoring);

        RightShift(sut, down: true, 1.0);
        scheduler.Advance(5);
        Assert.Equal(0, starts);
    }

    [Fact]
    public void T5_PT_15_DisabledKeyDoesNotMonitor()
    {
        var sut = MakeService(key: ModifierKey.None, hold: true, toggle: true);
        sut.Start();
        Assert.False(sut.IsMonitoring);
        Assert.Equal(0, scheduler.PendingCount);
    }

    [Fact]
    public void StopRemovesSubscriptionAndPendingCooldown()
    {
        var sut = MakeService();
        sut.Start();
        Assert.True(sut.IsMonitoring);
        sut.Stop();
        Assert.False(sut.IsMonitoring);
        Assert.Equal(0, scheduler.PendingCount);
    }

    [Fact]
    public void T5_PT_16_ResetAfterExternalCancel()
    {
        var sut = MakeService(hold: false, toggle: true);
        StartReady(sut);
        Tap(sut, 1.0);
        Tap(sut, 1.1);
        Assert.True(sut.IsHandsFreeMode);

        sut.ResetHandsFreeMode();
        Assert.False(sut.IsHandsFreeMode);
        Tap(sut, 3.0);
        Tap(sut, 3.1);
        Assert.True(sut.IsHandsFreeMode); // The toggle reports a start, not a stop.
    }

    [Fact]
    public void T5_PT_17_ConfiguratorAppliesSettings()
    {
        var settings = LoadSettings();
        settings.PushToTalkKey = ModifierKey.LeftAlt;
        settings.PushToTalkHoldEnabled = true;
        settings.PushToTalkToggleEnabled = true;
        settings.PushToTalkToggleTapCount = 3;
        settings.PushToTalkHoldStartDelaySeconds = 1.7;

        var sut = MakeService(key: ModifierKey.None, hold: false, toggle: false);
        var config = PushToTalkConfigurator.Dictation(settings);
        PushToTalkConfigurator.Apply(config, sut);

        Assert.Equal(ModifierKey.LeftAlt, sut.SelectedKey);
        Assert.True(sut.HoldModeEnabled);
        Assert.True(sut.ToggleModeEnabled);
        Assert.Equal(3, sut.ToggleTapCount);
        Assert.Equal(1.7, sut.HoldStartDelaySeconds);
        Assert.True(sut.IsMonitoring);

        settings.PushToTalkHoldEnabled = false;
        settings.PushToTalkToggleEnabled = false;
        PushToTalkConfigurator.Apply(PushToTalkConfigurator.Dictation(settings), sut);
        Assert.False(sut.IsMonitoring); // Monitoring is off when hold and tap are both off.

        // Mac: rightCommand, hold true, delay 0.8. Windows: translation hold is always off and has no delay setting.
        settings.TranslationPushToTalkKey = ModifierKey.RightCtrl;
        settings.TranslationPushToTalkToggleEnabled = false;
        var translation = PushToTalkConfigurator.Translation(settings);
        Assert.Equal(
            new PushToTalkConfigurator.Config(ModifierKey.RightCtrl, Hold: false, Toggle: false, settings.TranslationPushToTalkToggleTapCount, HoldDelay: 1.0),
            translation);
        Assert.False(translation.ShouldMonitor);
    }

    [Fact]
    public void T5_PT_18_DictationAndTranslationServicesAreIndependent()
    {
        var dictation = MakeService(key: ModifierKey.RightShift, hold: false, toggle: true);
        var translation = MakeService(key: ModifierKey.RightAlt, hold: false, toggle: true);
        int dictationToggles = 0, translationToggles = 0;
        dictation.OnToggle = () => dictationToggles++;
        translation.OnToggle = () => translationToggles++;
        dictation.Start();
        translation.Start();
        scheduler.Advance(0.5);

        foreach (var t in new[] { 1.0, 1.1 })
        {
            foreach (var target in new[] { dictation, translation })
            {
                target.HandleKey(ModifierKey.RightAlt, true, t, ModifierFamilies.Alt);
                target.HandleKey(ModifierKey.RightAlt, false, t + 0.05, ModifierFamilies.None);
            }
        }

        Assert.Equal(1, translationToggles);
        Assert.Equal(0, dictationToggles);
    }

    [Fact]
    public void IgnoredWhileAShortcutWithThePushToTalkKeyIsRecorded()
    {
        var sut = MakeService(hold: true, toggle: true, delay: 0.5);
        int toggles = 0, starts = 0;
        sut.OnToggle = () => toggles++;
        sut.OnKeyDown = () => starts++;
        StartReady(sut);

        session.Begin();
        Tap(sut, 1.0);
        Tap(sut, 1.1);
        RightShift(sut, down: true, 1.5);
        scheduler.Advance(1);
        Assert.Equal(0, toggles);
        Assert.Equal(0, starts);

        session.End();
        RightShift(sut, down: false, 2.6);
        Tap(sut, 3.0);
        Tap(sut, 3.1);
        Assert.Equal(1, toggles);
    }

    [Fact]
    public void KeyHeldWhenACaptureBeginsIsReleasedDuringIt()
    {
        var sut = MakeService(hold: true, toggle: false, delay: 0.5);
        var starts = 0;
        sut.OnKeyDown = () => starts++;
        StartReady(sut);

        RightShift(sut, down: true, 1.0);
        session.Begin();
        scheduler.Advance(1);
        Assert.Equal(0, starts);
        RightShift(sut, down: false, 2.0);
        session.End();

        RightShift(sut, down: true, 3.0);
        scheduler.Advance(0.5);
        Assert.Equal(1, starts);
    }

    // Windows rules (DECISIONS "Shortcuts v4", spec 01 section 1.1)

    private static void RightAlt(PushToTalkGesture sut, bool down, double t) =>
        sut.HandleKey(ModifierKey.RightAlt, down, t, down ? ModifierFamilies.Alt : ModifierFamilies.None);

    [Fact]
    public void Windows_AnotherKeyWhileRightAltIsDownCancelsThePendingHoldAndTheTapCount()
    {
        var sut = MakeService(key: ModifierKey.RightAlt, hold: true, toggle: true, tapCount: 2, delay: 0.5);
        int starts = 0, stops = 0, toggles = 0, aborts = 0;
        sut.OnKeyDown = () => starts++;
        sut.OnKeyUp = () => stops++;
        sut.OnToggle = () => toggles++;
        sut.OnHoldAborted = () => aborts++;
        StartReady(sut);

        // AltGr+letter: the hold never starts.
        RightAlt(sut, down: true, 1.0);
        sut.OtherKeyDown();
        scheduler.Advance(1);
        RightAlt(sut, down: false, 1.3);
        Assert.Equal(0, starts);
        Assert.Equal(0, stops);
        Assert.Equal(0, aborts);

        // That press does not count as a tap: one more tap inside the window is only the first tap.
        RightAlt(sut, down: true, 1.35);
        RightAlt(sut, down: false, 1.4);
        Assert.Equal(0, toggles);

        // A clean double tap still toggles.
        RightAlt(sut, down: true, 1.5);
        RightAlt(sut, down: false, 1.55);
        Assert.Equal(1, toggles);
    }

    [Fact]
    public void Windows_AnotherKeyAfterTheHoldStartedAbortsOnceAndNeverStops()
    {
        var sut = MakeService(key: ModifierKey.RightAlt, hold: true, toggle: false, delay: 0.5);
        int starts = 0, stops = 0, aborts = 0;
        sut.OnKeyDown = () => starts++;
        sut.OnKeyUp = () => stops++;
        sut.OnHoldAborted = () => aborts++;
        StartReady(sut);

        RightAlt(sut, down: true, 1.0);
        scheduler.Advance(0.5);
        Assert.Equal(1, starts);
        Assert.True(sut.IsHoldingToRecord);

        sut.OtherKeyDown();
        sut.OtherKeyDown();
        Assert.Equal(1, aborts);
        Assert.False(sut.IsHoldingToRecord);

        RightAlt(sut, down: false, 2.0);
        Assert.Equal(0, stops);
        Assert.Equal(1, aborts);

        // The next clean hold works again.
        RightAlt(sut, down: true, 3.0);
        scheduler.Advance(0.5);
        RightAlt(sut, down: false, 3.6);
        Assert.Equal(2, starts);
        Assert.Equal(1, stops);
    }

    [Fact]
    public void Windows_DoubleTapFollowedByAnotherKeyBeforeTheReleaseDoesNotToggle()
    {
        var sut = MakeService(key: ModifierKey.RightAlt, hold: true, toggle: true, tapCount: 2, delay: 0.5);
        int toggles = 0, starts = 0, aborts = 0;
        sut.OnToggle = () => toggles++;
        sut.OnKeyDown = () => starts++;
        sut.OnHoldAborted = () => aborts++;
        StartReady(sut);

        RightAlt(sut, down: true, 1.0);
        RightAlt(sut, down: false, 1.05);
        RightAlt(sut, down: true, 1.1);
        sut.OtherKeyDown();
        RightAlt(sut, down: false, 1.15);
        scheduler.Advance(1);

        Assert.Equal(0, toggles);
        Assert.False(sut.IsHandsFreeMode);
        Assert.Equal(0, starts);
        Assert.Equal(0, aborts);
    }

    [Fact]
    public void Windows_OtherKeyDownIsIgnoredWhileNotMonitoring()
    {
        var sut = MakeService(key: ModifierKey.RightAlt, hold: true, delay: 0.5);
        var aborts = 0;
        sut.OnHoldAborted = () => aborts++;

        sut.OtherKeyDown();
        Assert.Equal(0, aborts);
        Assert.False(sut.IsMonitoring);
    }
}

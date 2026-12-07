using System.Text.Json.Nodes;
using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Shortcuts;

namespace Diduny.Win.Core.Tests.Shortcuts;

/// <summary>Persistence of rebinding (00-plan P2 exit check: duplicate warning, system refused, off keeps keys).</summary>
public sealed class ShortcutSettingsTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "diduny-shortcuts-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(dir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_fresh_store_has_the_v4_defaults()
    {
        var settings = SettingsStore.Load(FilePath);
        Assert.All(ShortcutActions.All, a => Assert.Equal(a.HasDefault() ? ShortcutRules.Default(a) : null, settings.ShortcutKeysFor(a)));
        Assert.All(ShortcutActions.All, a => Assert.True(settings.IsShortcutEnabled(a)));
        Assert.Equal(2, settings.ShortcutPressCount(ShortcutAction.TranslateInPlace));
        Assert.Equal(2, settings.ShortcutPressCount(ShortcutAction.SwapSelectionLayout));
        Assert.Equal(3, settings.ShortcutPressCount(ShortcutAction.Cancel));
        Assert.Equal(1, settings.ShortcutPressCount(ShortcutAction.TranslateSelectedText));
    }

    [Fact]
    public void A_new_dictation_key_is_saved_with_the_Mac_key_name()
    {
        var settings = SettingsStore.Load(FilePath);
        var result = settings.TrySetShortcutKeys(ShortcutAction.Dictation, new ShortcutKeys.Modifier(ModifierKey.RightCtrl));
        Assert.Equal(ShortcutSaveStatus.Saved, result.Status);

        var json = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        Assert.Equal("rightCtrl", (string?)json["pushToTalkKey"]);
        Assert.Equal(new ShortcutKeys.Modifier(ModifierKey.RightCtrl), SettingsStore.Load(FilePath).ShortcutKeysFor(ShortcutAction.Dictation));
    }

    [Fact]
    public void A_new_chord_and_pair_persist()
    {
        var settings = SettingsStore.Load(FilePath);
        var chord = new ShortcutKeys.Chord(ModifierFamilies.Ctrl | ModifierFamilies.Shift, 0x14, false, 0x54);
        Assert.Equal(ShortcutSaveStatus.Saved, settings.TrySetShortcutKeys(ShortcutAction.TranslateSelectedText, chord).Status);
        var pair = new ShortcutKeys.Pair(ModifierFamilies.Ctrl | ModifierFamilies.Alt | ModifierFamilies.Shift);
        Assert.Equal(ShortcutSaveStatus.Saved, settings.TrySetShortcutKeys(ShortcutAction.TranslateInPlace, pair).Status);

        var reloaded = SettingsStore.Load(FilePath);
        Assert.Equal(chord, reloaded.ShortcutKeysFor(ShortcutAction.TranslateSelectedText));
        Assert.Equal(pair, reloaded.ShortcutKeysFor(ShortcutAction.TranslateInPlace));
    }

    [Fact]
    public void A_duplicate_is_refused_with_the_other_action_and_the_old_keys_stay()
    {
        var settings = SettingsStore.Load(FilePath);
        var result = settings.TrySetShortcutKeys(ShortcutAction.Dictation, new ShortcutKeys.Modifier(ModifierKey.RightShift));
        Assert.Equal(new ShortcutSaveResult(ShortcutSaveStatus.Duplicate, ShortcutAction.VoiceTranslation), result);
        Assert.Equal(ModifierKey.RightAlt, settings.PushToTalkKey);
    }

    [Fact]
    public void A_system_shortcut_is_refused()
    {
        var settings = SettingsStore.Load(FilePath);
        var altTab = new ShortcutKeys.Chord(ModifierFamilies.Alt, 0x0F, false, 0x09);
        Assert.Equal(ShortcutSaveStatus.SystemShortcut, settings.TrySetShortcutKeys(ShortcutAction.TranslateSelectedText, altTab).Status);
        Assert.Equal(ShortcutSaveStatus.SystemShortcut, settings.TrySetShortcutKeys(ShortcutAction.Dictation, new ShortcutKeys.Modifier(ModifierKey.LeftWin)).Status);
        Assert.Equal(ShortcutRules.Default(ShortcutAction.TranslateSelectedText), settings.ShortcutKeysFor(ShortcutAction.TranslateSelectedText));
    }

    [Fact]
    public void Keys_of_another_kind_throw()
    {
        var settings = SettingsStore.Load(FilePath);
        Assert.Throws<ArgumentException>(() => settings.TrySetShortcutKeys(ShortcutAction.Dictation, ShortcutRules.Escape));
    }

    [Theory]
    [InlineData(ShortcutAction.TranslateInPlace)]
    [InlineData(ShortcutAction.SwapSelectionLayout)]
    [InlineData(ShortcutAction.TranslateSelectedText)]
    [InlineData(ShortcutAction.Cancel)]
    [InlineData(ShortcutAction.VoiceTranslation)]
    public void Switching_an_action_off_keeps_its_keys(ShortcutAction action)
    {
        var settings = SettingsStore.Load(FilePath);
        var before = settings.ShortcutKeysFor(action);
        settings.SetShortcutEnabled(action, false);

        var reloaded = SettingsStore.Load(FilePath);
        Assert.False(reloaded.IsShortcutEnabled(action));
        Assert.Equal(before, reloaded.ShortcutKeysFor(action));
        reloaded.SetShortcutEnabled(action, true);
        Assert.True(reloaded.IsShortcutEnabled(action));
    }

    [Fact]
    public void Press_counts_outside_the_range_are_ignored()
    {
        var settings = SettingsStore.Load(FilePath);
        settings.SetShortcutPressCount(ShortcutAction.TranslateInPlace, 1);
        Assert.Equal(2, settings.ShortcutPressCount(ShortcutAction.TranslateInPlace));
        settings.SetShortcutPressCount(ShortcutAction.TranslateInPlace, 3);
        settings.SetShortcutPressCount(ShortcutAction.TranslateSelectedText, 2);
        var reloaded = SettingsStore.Load(FilePath);
        Assert.Equal(3, reloaded.ShortcutPressCount(ShortcutAction.TranslateInPlace));
        Assert.Equal(2, reloaded.ShortcutPressCount(ShortcutAction.TranslateSelectedText));
    }

    [Fact]
    public void Pass_through_apps_are_lowercase_file_names_without_duplicates()
    {
        var settings = SettingsStore.Load(FilePath);
        settings.ShortcutPassThroughApps = ["WINWORD.EXE", " mstsc.exe", "winword.exe", " "];
        Assert.Equal(["winword.exe", "mstsc.exe"], SettingsStore.Load(FilePath).ShortcutPassThroughApps);
    }
}

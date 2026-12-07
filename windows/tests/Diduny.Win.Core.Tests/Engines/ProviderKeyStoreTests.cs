using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Engines;

// Port of: ProviderKeyStoreTests (DidunyTests/ProviderKeyStoreTests.swift), all 8 tests.
public sealed class ProviderKeyStoreTests : EngineTestBase
{
    private const string Sentinel = "sk_TEST_SENTINEL_0123456789";
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal) { MeetingEngineIds.DidunyCloud, "elevenlabs", "other" };

    private readonly MemorySecretStore keychain = new();
    private readonly ProviderKeyStore store;

    public ProviderKeyStoreTests() => store = new ProviderKeyStore(keychain);

    private ModeDefaults Modes => new(Settings, Known);

    private ProviderDefaultsStore Defaults => new(Settings, Known);

    [Fact]
    public void Save_load_overwrite_remove_isolated_per_provider()
    {
        store.Save(Sentinel, "elevenlabs");
        store.Save("other-key", "other");
        Assert.Equal(Sentinel, store.Key("elevenlabs"));
        store.Save("sk_new_value_9999", "elevenlabs");
        Assert.Equal("sk_new_value_9999", store.Key("elevenlabs"));
        store.Remove("elevenlabs", Modes);
        Assert.Null(store.Key("elevenlabs"));
        Assert.Equal("other-key", store.Key("other"));
    }

    [Fact]
    public void Persists_across_store_instances()
    {
        store.Save(Sentinel, "elevenlabs");
        Assert.Equal(Sentinel, new ProviderKeyStore(keychain).Key("elevenlabs"));
        Assert.Equal(Sentinel, keychain.Read("byok.elevenlabs.apiKey"));
    }

    [Fact]
    public void Mask_shows_at_most_last_4()
    {
        store.Save(Sentinel, "elevenlabs");
        var masked = store.MaskedKey("elevenlabs")!;
        Assert.EndsWith("6789", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINEL", masked, StringComparison.Ordinal);
        Assert.Equal("••••••••", ProviderKeyStore.Mask("abcd"));
    }

    [Fact]
    public void Trims_whitespace_and_rejects_empty()
    {
        store.Save($"  {Sentinel}\n", "elevenlabs");
        Assert.Equal(Sentinel, store.Key("elevenlabs"));
        var error = Assert.Throws<ProviderKeyStoreException>(() => store.Save("   \n", "elevenlabs"));
        Assert.Equal(ProviderKeyStoreError.EmptyKey, error.Error);
    }

    [Fact]
    public void Key_never_in_settings_or_errors()
    {
        store.Save(Sentinel, "elevenlabs");
        Settings.SelectedWhisperModel = "ggml-tiny";
        var file = Path.Combine(Root, "settings.json");
        Assert.DoesNotContain(Sentinel, File.Exists(file) ? File.ReadAllText(file) : string.Empty, StringComparison.Ordinal);
        var failing = new ProviderKeyStore(new MemorySecretStore(failOnWriteKey: ProviderKeyStore.Account("elevenlabs")));
        var error = Assert.Throws<ProviderKeyStoreException>(() => failing.Save(Sentinel, "elevenlabs"));
        Assert.Equal(ProviderKeyStoreError.StoreFailed, error.Error);
        Assert.DoesNotContain(Sentinel, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Remove_resets_defaults_and_returns_affected_modes()
    {
        store.Save(Sentinel, "elevenlabs");
        var eleven = new JobProviderSelection("elevenlabs", "scribe_v2_realtime");
        Modes.SetSelection(eleven, SttJob.Dictation);
        Modes.SetSelection(eleven, SttJob.Meeting);

        var affected = store.Remove("elevenlabs", Modes);

        Assert.Equal(2, affected.Count);
        Assert.Contains(ProviderDefaultsStore.StorageKey(SttJob.Dictation), affected);
        Assert.Contains(ModeDefaults.StorageKey(MeetingSegment.Cloud), affected);
        foreach (var job in SttJobExtensions.All)
        {
            Assert.NotEqual("elevenlabs", Modes.Selection(job).ProviderId);
        }
    }

    [Fact]
    public void Saving_a_key_does_not_change_defaults()
    {
        store.Save(Sentinel, "elevenlabs");
        foreach (var job in SttJobExtensions.All)
        {
            Assert.Equal(JobProviderSelection.DidunyCloud, Defaults.Selection(job));
        }
    }

    [Fact]
    public void Defaults_fresh_install_is_cloud_per_job_persists_unknown_falls_back()
    {
        foreach (var job in SttJobExtensions.All)
        {
            Assert.Equal(JobProviderSelection.DidunyCloud, Defaults.Selection(job));
        }

        var other = new JobProviderSelection("other", "m");
        Defaults.SetSelection(other, SttJob.File);
        Assert.Equal(other, Defaults.Selection(SttJob.File));
        Assert.Equal(JobProviderSelection.DidunyCloud, Defaults.Selection(SttJob.Dictation));
        Defaults.SetSelection(new JobProviderSelection("gone"), SttJob.Meeting);
        Assert.Equal(JobProviderSelection.DidunyCloud, Defaults.Selection(SttJob.Meeting));
    }
}

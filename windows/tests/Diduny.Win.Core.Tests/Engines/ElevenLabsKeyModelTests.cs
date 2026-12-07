using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.ElevenLabs;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Engines;

// Port of: AddKeyState and KeyPopupState behaviour (Diduny/Features/Settings/Providers/ElevenLabsKeyModel.swift;
// the Mac checks them in ProvidersUITests): spec 10 section 8.7 "wrong key stores nothing", "remove → back to Cloud".
public sealed class ElevenLabsKeyModelTests : EngineTestBase
{
    private const string Key = "sk_live_abcdefgh1234";

    private readonly ProviderKeyStore keys = new(new MemorySecretStore());
    private readonly FakeAccount account = new();

    private sealed class FakeAccount : IElevenLabsAccount
    {
        public ProviderHealth Health { get; set; } = ProviderHealth.Healthy("starter");

        public Func<ProviderUsage> Usage { get; set; } = () => new ProviderUsage("starter", 1200, 10000, null);

        public List<string> Tested { get; } = [];

        public Task<ProviderHealth> TestConnectionAsync(string apiKey, CancellationToken cancellationToken = default)
        {
            Tested.Add(apiKey);
            return Task.FromResult(Health);
        }

        public Task<ProviderUsage> FetchUsageAsync(string apiKey, CancellationToken cancellationToken = default) => Task.FromResult(Usage());
    }

    private ModeDefaults Modes => new(Settings);

    [Fact]
    public async Task A_rejected_key_is_not_stored()
    {
        account.Health = ProviderHealth.Failed(new ElevenLabsException(ElevenLabsErrorKind.InvalidKey));
        var add = new AddKeyState(keys, account) { Input = "  bad-key  " };

        Assert.False(await add.SaveAsync());

        Assert.Equal(AddKeyPhase.Invalid, add.Phase);
        Assert.False(keys.HasKey(MeetingEngineIds.ElevenLabs));
        Assert.Equal(["bad-key"], account.Tested);
    }

    [Fact]
    public async Task A_valid_key_is_saved_and_a_network_failure_keeps_it()
    {
        var add = new AddKeyState(keys, account) { Input = Key };
        Assert.True(await add.SaveAsync());
        Assert.Equal(AddKeyPhase.Saved, add.Phase);
        Assert.Equal(Key, keys.Key(MeetingEngineIds.ElevenLabs));
        Assert.Equal(string.Empty, add.Input);

        keys.Delete(MeetingEngineIds.ElevenLabs);
        account.Health = ProviderHealth.Failed(new ElevenLabsException(ElevenLabsErrorKind.Network));
        Assert.True(await new AddKeyState(keys, account) { Input = Key }.SaveAsync());
        Assert.True(keys.HasKey(MeetingEngineIds.ElevenLabs));
    }

    [Fact]
    public void Save_is_disabled_for_an_empty_field()
    {
        Assert.False(new AddKeyState(keys, account) { Input = "   " }.CanSave);
        Assert.True(new AddKeyState(keys, account) { Input = Key }.CanSave);
    }

    [Fact]
    public async Task Refresh_fills_connection_and_usage_a_key_without_user_read_works()
    {
        keys.Save(Key, MeetingEngineIds.ElevenLabs);
        var popup = new KeyPopupState(keys, account, Modes);
        Assert.Equal("••••••••1234", popup.MaskedKey);

        await popup.RefreshAsync();
        Assert.Equal(new KeyConnection(KeyConnectionKind.Works, "starter"), popup.Connection);
        Assert.Equal(KeyUsageKind.Loaded, popup.Usage.Kind);
        Assert.Equal(1200, popup.Usage.Usage!.CreditsUsed);

        account.Usage = () => throw new ElevenLabsException(ElevenLabsErrorKind.UserReadNotGranted);
        await popup.RefreshAsync();
        Assert.Equal(KeyConnectionKind.Works, popup.Connection.Kind);
        Assert.Equal(KeyUsageKind.Unavailable, popup.Usage.Kind);
    }

    [Fact]
    public async Task Replace_with_a_rejected_key_restores_the_old_key()
    {
        keys.Save(Key, MeetingEngineIds.ElevenLabs);
        var popup = new KeyPopupState(keys, account, Modes);
        popup.BeginReplace();
        popup.Replacement = "sk_wrong";
        account.Health = ProviderHealth.Failed(new ElevenLabsException(ElevenLabsErrorKind.InvalidKey));

        await popup.SaveReplacementAsync();

        Assert.Equal(Key, keys.Key(MeetingEngineIds.ElevenLabs));
        Assert.True(popup.IsReplacing);
        Assert.Equal(new KeyConnection(KeyConnectionKind.Failed, Error: ElevenLabsErrorKind.InvalidKey), popup.Connection);
    }

    [Fact]
    public void Remove_asks_first_then_sends_modes_back_to_Diduny_Cloud()
    {
        keys.Save(Key, MeetingEngineIds.ElevenLabs);
        Modes.SetSelection(new JobProviderSelection(MeetingEngineIds.ElevenLabs, ElevenLabsProvider.RealtimeModelId), SttJob.Dictation);
        var popup = new KeyPopupState(keys, account, Modes);

        Assert.Empty(popup.ConfirmRemove());
        Assert.True(keys.HasKey(MeetingEngineIds.ElevenLabs));
        popup.ArmRemove();
        popup.PopupClosed();
        Assert.False(popup.RemoveArmed);

        popup.ArmRemove();
        var affected = popup.ConfirmRemove();

        Assert.Single(affected);
        Assert.False(keys.HasKey(MeetingEngineIds.ElevenLabs));
        Assert.Null(popup.MaskedKey);
        Assert.Equal(MeetingEngineIds.DidunyCloud, Modes.Engine(SttJob.Dictation));
    }
}

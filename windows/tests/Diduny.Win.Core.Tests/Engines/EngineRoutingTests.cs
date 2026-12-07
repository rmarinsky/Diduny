using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Tests.Engines;

// Port of: EffectiveEngineResolverTests (DidunyTests/EffectiveEngineResolverTests.swift), 7 tests; Apple Speech is
// dropped (DECISIONS 7): overrideWins uses ElevenLabs, chain ends in none where the Mac ran Apple Speech.
// RunTimeRoutingTests (DidunyTests/RunTimeRoutingTests.swift) runs the Mac migration fixtures, which Windows does not
// have; the routing rules they check (signed out → local Whisper, Turbo cannot translate) are ported as Windows tests.
public sealed class EngineRoutingTests : EngineTestBase
{
    private const string Turbo = WhisperModelCatalog.RecommendedName;
    private static readonly EngineReadiness NotDownloaded = new(EngineReadinessState.NotDownloaded, 480_000_000);
    private static readonly EngineReadiness Ready = new(EngineReadinessState.Ready);

    private ModeDefaults Modes => new(Settings);

    private static Func<string, EngineReadiness> Readiness(params (string Engine, EngineReadiness State)[] states) =>
        engine => states.FirstOrDefault(s => s.Engine == engine).State ?? Ready;

    private static WhisperState Whisper(string? selected = null, params string[] downloaded) =>
        new(new HashSet<string>(downloaded, StringComparer.Ordinal), selected);

    private ResolveResult Resolve(SttJob job, Func<string, EngineReadiness> readiness, WhisperState? whisper = null, MeetingSegment? segment = null, JobProviderSelection? @override = null) =>
        EffectiveEngineResolver.Resolve(job, Modes, readiness, whisper ?? WhisperState.None, segment, @override);

    // MARK: EffectiveEngineResolver

    [Fact]
    public void An_explicitly_picked_Parakeet_that_is_not_downloaded_refuses()
    {
        var notDownloaded = new EngineReadiness(EngineReadinessState.NotDownloaded, 1);
        var result = Resolve(SttJob.Dictation, Readiness((MeetingEngineIds.Parakeet, notDownloaded)), Whisper(null, Turbo), @override: new JobProviderSelection(MeetingEngineIds.Parakeet));
        Assert.Equal(ResolveResult.NoEngine(notDownloaded), result);
    }

    [Fact]
    public void The_override_wins()
    {
        var result = Resolve(SttJob.Dictation, Readiness(), @override: new JobProviderSelection(MeetingEngineIds.ElevenLabs));
        Assert.Equal(ResolveResult.Engine(MeetingEngineIds.ElevenLabs, null), result);
    }

    [Fact]
    public void Defaults_resolve_when_ready_meeting_uses_starts_in()
    {
        Assert.Equal(ResolveResult.Engine(MeetingEngineIds.DidunyCloud, null), Resolve(SttJob.Dictation, Readiness()));
        Assert.Equal(ResolveResult.Engine(MeetingEngineIds.DidunyCloud, null), Resolve(SttJob.Meeting, Readiness()));
        Assert.Equal(ResolveResult.Engine(MeetingEngineIds.Whisper, null), Resolve(SttJob.Meeting, Readiness(), segment: MeetingSegment.ThisPc));
    }

    [Fact]
    public void Parakeet_missing_uses_Large_v3_Turbo_for_record_only_and_files()
    {
        var readiness = Readiness((MeetingEngineIds.Parakeet, NotDownloaded));
        var expected = ResolveResult.Fallback(MeetingEngineIds.Whisper, Turbo, NotDownloaded);
        Modes.SetSelection(new JobProviderSelection(MeetingEngineIds.Parakeet), MeetingSegment.RecordOnly);
        Modes.SetSelection(new JobProviderSelection(MeetingEngineIds.Parakeet), SttJob.File);
        Assert.Equal(expected, Resolve(SttJob.Meeting, readiness, Whisper("ggml-tiny", Turbo, "ggml-tiny"), MeetingSegment.RecordOnly));
        Assert.Equal(expected, Resolve(SttJob.File, readiness, Whisper(null, Turbo)));
    }

    [Fact]
    public void Unsupported_hardware_falls_back_too()
    {
        var unsupported = new EngineReadiness(EngineReadinessState.UnsupportedHardware);
        Modes.SetSelection(new JobProviderSelection(MeetingEngineIds.Parakeet), SttJob.File);
        var result = Resolve(SttJob.File, Readiness((MeetingEngineIds.Parakeet, unsupported)), Whisper(null, Turbo));
        Assert.Equal(ResolveResult.Fallback(MeetingEngineIds.Whisper, Turbo, unsupported), result);
    }

    [Fact]
    public void No_Turbo_uses_the_selected_downloaded_Whisper_model_then_none()
    {
        var readiness = Readiness((MeetingEngineIds.Parakeet, NotDownloaded));
        Modes.SetSelection(new JobProviderSelection(MeetingEngineIds.Parakeet), SttJob.File);
        Assert.Equal(ResolveResult.Fallback(MeetingEngineIds.Whisper, "ggml-tiny", NotDownloaded), Resolve(SttJob.File, readiness, Whisper("ggml-tiny", "ggml-tiny")));
        Assert.Equal(ResolveResult.NoEngine(NotDownloaded), Resolve(SttJob.File, readiness, Whisper("ggml-tiny")));
    }

    [Fact]
    public void Other_engines_that_are_not_ready_do_not_fall_back()
    {
        var signedOut = new EngineReadiness(EngineReadinessState.SignedOut);
        Assert.Equal(ResolveResult.NoEngine(signedOut), Resolve(SttJob.Dictation, Readiness((MeetingEngineIds.DidunyCloud, signedOut)), Whisper(null, Turbo)));
    }

    // MARK: RunTimeRouting (Windows)

    private RunTimeRoute Route(SttJob job, bool signedIn, WhisperState whisper, Func<string, EngineReadiness>? readiness = null) =>
        RunTimeRouting.Route(job, Modes, readiness ?? Readiness(), whisper, signedIn);

    [Fact]
    public void Signed_in_cloud_default_routes_to_the_cloud()
    {
        var route = Route(SttJob.Dictation, signedIn: true, Whisper(Turbo, Turbo));
        Assert.True(route.IsCloud);
        Assert.Null(RunTimeRouting.StartError(route));
    }

    [Fact]
    public void Signed_out_cloud_runs_the_selected_downloaded_Whisper_model()
    {
        foreach (var job in new[] { SttJob.Dictation, SttJob.DictationTranslation })
        {
            var route = Route(job, signedIn: false, Whisper("ggml-tiny", "ggml-tiny", Turbo));
            Assert.Equal(new RunTimeRoute(MeetingEngineIds.Whisper, "ggml-tiny", null), route);
            Assert.Null(RunTimeRouting.StartError(route));
        }
    }

    [Fact]
    public void Signed_out_without_a_model_refuses_with_the_sign_in_error()
    {
        var route = Route(SttJob.Dictation, signedIn: false, Whisper("ggml-tiny"));
        Assert.Equal(StartRefusal.SignedOut, RunTimeRouting.StartError(route));
    }

    [Fact]
    public void A_local_engine_that_is_not_ready_refuses_and_an_ElevenLabs_without_key_is_unavailable()
    {
        Modes.SetSelection(new JobProviderSelection(MeetingEngineIds.Whisper, "ggml-base"), SttJob.Dictation);
        var whisper = Route(SttJob.Dictation, true, WhisperState.None, Readiness((MeetingEngineIds.Whisper, NotDownloaded)));
        Assert.Equal(StartRefusal.LocalEngineNotReady, RunTimeRouting.StartError(whisper));

        Modes.SetSelection(new JobProviderSelection(MeetingEngineIds.ElevenLabs), SttJob.Dictation);
        var eleven = Route(SttJob.Dictation, true, WhisperState.None, Readiness((MeetingEngineIds.ElevenLabs, new EngineReadiness(EngineReadinessState.NeedsKey))));
        Assert.Equal(StartRefusal.EngineUnavailable, RunTimeRouting.StartError(eleven));
    }

    [Fact]
    public void A_picked_Whisper_model_runs_as_picked()
    {
        Modes.SetSelection(new JobProviderSelection(MeetingEngineIds.Whisper, "ggml-base"), SttJob.Dictation);
        Assert.Equal(new RunTimeRoute(MeetingEngineIds.Whisper, "ggml-base", null), Route(SttJob.Dictation, true, Whisper("ggml-base", "ggml-base")));
    }

    [Theory]
    [InlineData("ggml-large-v3", "en", true, RunTimeRouting.LocalTranslation.Whisper)]
    [InlineData("ggml-large-v3-turbo", "en", true, RunTimeRouting.LocalTranslation.DidunyStep)]
    [InlineData("ggml-base.en", "en", true, RunTimeRouting.LocalTranslation.DidunyStep)]
    [InlineData("ggml-large-v3", "pl", true, RunTimeRouting.LocalTranslation.DidunyStep)]
    [InlineData("ggml-large-v3-turbo", "en", false, RunTimeRouting.LocalTranslation.SignInNeeded)]
    [InlineData("ggml-small", "en", false, RunTimeRouting.LocalTranslation.Whisper)]
    public void Turbo_and_English_only_models_do_not_translate_themselves(string model, string target, bool signedIn, RunTimeRouting.LocalTranslation expected) =>
        Assert.Equal(expected, RunTimeRouting.LocalTranslationFor(model, target, signedIn));

    [Fact]
    public void New_install_defaults_are_cloud_and_a_this_PC_meeting_is_Whisper()
    {
        Assert.Equal(MeetingEngineIds.DidunyCloud, Modes.Engine(SttJob.Dictation));
        Assert.Equal(MeetingEngineIds.DidunyCloud, Modes.Engine(SttJob.DictationTranslation));
        Assert.Equal(MeetingEngineIds.Whisper, Modes.Selection(MeetingSegment.ThisPc).ProviderId);
        Assert.Equal("sttJobDefault.meeting.thisMac", ModeDefaults.StorageKey(MeetingSegment.ThisPc));
    }
}

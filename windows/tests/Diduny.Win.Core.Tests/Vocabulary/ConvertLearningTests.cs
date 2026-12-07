using Diduny.Win.Core.Tests.Typing;
using Diduny.Win.Core.Time;
using Diduny.Win.Core.Typing;
using Diduny.Win.Core.Typing.Papuga;
using Diduny.Win.Core.Vocabulary;

namespace Diduny.Win.Core.Tests.Vocabulary;

/// <summary>Spec 13 section 18.6 step 3: three manual Convert switches of the same token give a waiting replacement.</summary>
public sealed class ConvertLearningTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "diduny-vocab-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Three_Convert_runs_of_the_same_token_propose_a_replacement()
    {
        var settings = new Settings();
        var store = new VocabularyStore(settings, directory, new FixedClock(), (_, _) => false, () => false);
        var ports = new Ports("ігзф");
        var flow = new ConvertSelectionFlow(ports, (_, _) => Task.CompletedTask) { Converted = c => store.ObserveManualSwitch(c.Original, c.Converted) };

        for (var i = 0; i < 2; i++)
        {
            await flow.RunAsync(TestContext.Current.CancellationToken);
            Assert.Empty(store.Pending);
        }

        await flow.RunAsync(TestContext.Current.CancellationToken);
        var item = Assert.Single(store.Pending);
        Assert.Equal(new VocabularyPendingKind.Replacement("ігзф", "supa"), item.Kind);
        Assert.Equal(new VocabularyEvidence(VocabularySignal.ManualSwitch, 3, 1), item.Evidence);
    }

    [Fact]
    public async Task A_failed_paste_and_a_phrase_teach_nothing()
    {
        var settings = new Settings();
        var store = new VocabularyStore(settings, directory, new FixedClock(), (_, _) => false, () => false);
        var failing = new Ports("ігзф") { PasteSucceeds = false };
        var phrase = new Ports("ігзф ігзф");
        foreach (var ports in new[] { failing, phrase })
        {
            var flow = new ConvertSelectionFlow(ports, (_, _) => Task.CompletedTask) { Converted = c => store.ObserveManualSwitch(c.Original, c.Converted) };
            for (var i = 0; i < 3; i++)
            {
                await flow.RunAsync(TestContext.Current.CancellationToken);
            }
        }

        Assert.Empty(store.Pending);
        Assert.False(File.Exists(Path.Combine(directory, VocabularyStore.EvidenceFileName)));
    }

    private sealed class FixedClock : IWallClock
    {
        public DateTimeOffset UtcNow { get; } = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    }

    private sealed class Settings : IVocabularyLearningSettings
    {
        public bool LearnVocabulary => true;

        public IReadOnlyList<string> SpeechVocabularyTerms { get; set; } = [];

        public IReadOnlyList<CustomAutoReplaceRule> CustomReplaceRules { get; set; } = [];
    }

    private sealed class Ports(string selection) : IConvertSelectionPorts
    {
        private string current = "uk";

        public bool PasteSucceeds { get; init; } = true;

        public bool HintsEnabled => false;

        public Task<IDisposable> AcquireClipboardAsync(CancellationToken cancellationToken) => Task.FromResult<IDisposable>(new Release());

        public Task<CapturedSelection?> CaptureSelectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<CapturedSelection?>(new CapturedSelection(selection, 1));

        public Task<bool> ReplaceSelectionAsync(string text, uint processId, CancellationToken cancellationToken) => Task.FromResult(PasteSucceeds);

        public IReadOnlyList<string> OrderedLayouts() => ["en", "uk"];

        public string CurrentLayout() => current;

        public KeyboardLayoutMap? Map(string layoutId) => FakeLayouts.ById.GetValueOrDefault(layoutId);

        public void RequestLayout(string layoutId) => current = layoutId;

        public void ShowSwapped()
        {
        }

        public void ShowLayoutNotSwitched()
        {
        }

        private sealed class Release : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}

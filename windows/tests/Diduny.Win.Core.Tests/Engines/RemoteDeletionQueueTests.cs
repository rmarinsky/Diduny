using System.Text.Json;
using Diduny.Win.Core.Engines;

namespace Diduny.Win.Core.Tests.Engines;

// Port of: RemoteDeletionQueueTests (DidunyTests/RemoteDeletionQueueTests.swift), all 8 tests.
public sealed class RemoteDeletionQueueTests : EngineTestBase
{
    private const string Provider = "elevenlabs";
    private const string Sentinel = "sk_TEST_SENTINEL_0123456789";

    private readonly List<string> notices = [];
    private DateTimeOffset clock = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
    private string? key = Sentinel;

    private string FilePath => Path.Combine(Root, "rdq", "queue.json");

    private sealed class FakeDeleter(params RemoteDeleteResult[] results) : IRemoteTranscriptDeleter
    {
        private readonly Queue<RemoteDeleteResult> results = new(results);

        public List<string> Calls { get; } = [];

        public Task<RemoteDeleteResult> DeleteTranscriptAsync(string remoteId, string apiKey)
        {
            Calls.Add(remoteId);
            return Task.FromResult(results.Count == 0 ? RemoteDeleteResult.Deleted : results.Dequeue());
        }
    }

    private RemoteDeletionQueue Queue(FakeDeleter deleter) =>
        new(FilePath, new Dictionary<string, IRemoteTranscriptDeleter> { [Provider] = deleter }, _ => key, () => clock, notices.Add);

    [Fact]
    public void Persisted_record_holds_only_ids_and_no_key()
    {
        Queue(new FakeDeleter()).Enqueue(Provider, "tx_1");
        var text = File.ReadAllText(FilePath);
        Assert.Contains("tx_1", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, text, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(text);
        var names = doc.RootElement[0].EnumerateObject().Select(p => p.Name).Order();
        Assert.Equal(["attempts", "nextAttemptAt", "providerID", "remoteID"], names);
    }

    [Fact]
    public async Task Deleted_and_not_found_remove_the_entry()
    {
        var queue = Queue(new FakeDeleter(RemoteDeleteResult.Deleted, RemoteDeleteResult.NotFound));
        queue.Enqueue(Provider, "a");
        queue.Enqueue(Provider, "b");
        await queue.ProcessAsync();
        Assert.Empty(queue.Pending);
    }

    [Fact]
    public async Task Retry_later_keeps_the_entry_with_backoff()
    {
        var deleter = new FakeDeleter(RemoteDeleteResult.RetryLater, RemoteDeleteResult.RetryLater);
        var queue = Queue(deleter);
        queue.Enqueue(Provider, "a");
        await queue.ProcessAsync();
        var entry = queue.Pending[0];
        Assert.Equal(1, entry.Attempts);
        Assert.Equal(clock.AddSeconds(5), entry.NextAttemptAt);
        await queue.ProcessAsync();
        Assert.Single(deleter.Calls);
        clock = clock.AddSeconds(5);
        await queue.ProcessAsync();
        entry = queue.Pending[0];
        Assert.Equal(2, entry.Attempts);
        Assert.Equal(clock.AddSeconds(10), entry.NextAttemptAt);
    }

    [Fact]
    public async Task Unauthorized_drops_the_entry_and_notifies_once()
    {
        var queue = Queue(new FakeDeleter(RemoteDeleteResult.Unauthorized, RemoteDeleteResult.Unauthorized));
        queue.Enqueue(Provider, "a");
        queue.Enqueue(Provider, "b");
        await queue.ProcessAsync();
        Assert.Empty(queue.Pending);
        Assert.Equal([Provider], notices);
    }

    [Fact]
    public async Task Relaunch_retries_pending_deletes()
    {
        var first = Queue(new FakeDeleter(RemoteDeleteResult.RetryLater));
        first.Enqueue(Provider, "a");
        await first.ProcessAsync();
        clock = clock.AddSeconds(60);
        var relaunched = Queue(new FakeDeleter(RemoteDeleteResult.Deleted));
        Assert.Single(relaunched.Pending);
        await relaunched.ProcessAsync();
        Assert.Empty(relaunched.Pending);
    }

    [Fact]
    public void Duplicate_ids_are_deduplicated()
    {
        var queue = Queue(new FakeDeleter());
        queue.Enqueue(Provider, "a");
        queue.Enqueue(Provider, "a");
        Assert.Single(queue.Pending);
    }

    [Fact]
    public async Task Key_removal_keeps_entries_saving_a_key_retries()
    {
        var deleter = new FakeDeleter(RemoteDeleteResult.Deleted);
        var queue = Queue(deleter);
        queue.Enqueue(Provider, "a");
        key = null;
        await queue.ProcessAsync();
        Assert.Empty(deleter.Calls);
        Assert.Single(queue.Pending);
        key = Sentinel;
        await queue.ProcessAsync();
        Assert.Empty(queue.Pending);
    }

    [Fact]
    public void Corrupt_file_starts_empty()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "not json");
        Assert.Empty(Queue(new FakeDeleter()).Pending);
    }
}

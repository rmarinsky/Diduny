using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Tests.Library;

/// <summary>The async front the app calls (Windows only; no Swift counterpart).</summary>
public sealed class RecordingsLibraryTests : LibraryTestBase
{
    [Fact]
    public async Task Calls_run_in_order_and_publish_snapshots_with_Changed()
    {
        using var library = new RecordingsLibrary(Paths, Options());
        var changes = 0;
        library.Changed += (_, _) => Interlocked.Increment(ref changes);

        await library.LoadAsync(TestContext.Current.CancellationToken);
        Assert.True(library.IsLoaded);
        Assert.Empty(library.Items);

        var tasks = Enumerable.Range(0, 10)
            .Select(i => library.AddAsync([1], new NewRecording { Type = RecordingType.Voice, DurationSeconds = i }, forceSave: true))
            .ToList();
        var ids = await Task.WhenAll(tasks);

        Assert.Equal(10, library.Items.Count);
        Assert.Equal(10, ReadMetadata().Count);
        Assert.True(changes >= 2);

        Assert.True(await library.UpdateAsync(ids[0]!.Value, r => r with { Title = "Named" }));
        Assert.Equal("Named", library.Items.Single(r => r.Id == ids[0]).Title);
        Assert.True(File.Exists(library.AudioPath(library.Items[0])));

        Assert.True(await library.DeleteAsync([ids[1]!.Value, ids[2]!.Value]));
        Assert.Equal(8, library.Items.Count);
        Assert.Equal(10, library.UsageStatRows.Count);
    }

    [Fact]
    public async Task Calls_before_load_fail()
    {
        using var library = new RecordingsLibrary(Paths, Options());
        await Assert.ThrowsAsync<InvalidOperationException>(() => library.DeleteAsync([Guid.NewGuid()]));
    }

    [Fact]
    public async Task ApplyRetention_removes_expired_rows()
    {
        DictationRetention = HistoryRetentionPolicy.Days7;
        using var library = new RecordingsLibrary(Paths, Options());
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await library.AddAsync([1], new NewRecording { Type = RecordingType.Voice, DurationSeconds = 1 }, forceSave: true);

        await library.ApplyRetentionAsync(Now.AddDays(8));

        Assert.Empty(library.Items);
        Assert.Single(library.UsageStatRows);
    }
}

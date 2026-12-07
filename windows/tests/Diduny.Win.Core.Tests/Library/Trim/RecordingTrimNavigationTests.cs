using Diduny.Win.Core.Library.Trim;

namespace Diduny.Win.Core.Tests.Library.Trim;

// Port of: RecordingTrimNavigationTests (DidunyTests/RecordingTrimNavigationTests.swift), all 3 cases; the guard is async.
public sealed class RecordingTrimNavigationTests
{
    [Fact]
    public async Task NavigationAllowedWithoutEditor()
    {
        var navigation = new RecordingTrimNavigation();
        Assert.False(navigation.IsEditing);
        Assert.True(await navigation.RequestLeaveAsync());
    }

    [Fact]
    public async Task KeepEditingBlocksNavigationAndRetainsGuard()
    {
        var navigation = new RecordingTrimNavigation { CanLeave = () => Task.FromResult(false) };
        Assert.True(navigation.IsEditing);
        Assert.False(await navigation.RequestLeaveAsync());
        Assert.True(navigation.IsEditing);
    }

    [Fact]
    public async Task GuardRunsOnEachRequestAndCanClearAfterSaveOrDiscard()
    {
        var navigation = new RecordingTrimNavigation();
        var requests = 0;
        navigation.CanLeave = () =>
        {
            requests++;
            return Task.FromResult(requests > 1);
        };
        Assert.False(await navigation.RequestLeaveAsync());
        Assert.True(await navigation.RequestLeaveAsync());
        Assert.Equal(2, requests);
        navigation.CanLeave = null;
        Assert.False(navigation.IsEditing);
        Assert.True(await navigation.RequestLeaveAsync());
    }
}

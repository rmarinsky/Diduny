using Diduny.Win.Native.Input;

namespace Diduny.Win.Native.Tests;

public class HookWatchdogRuleTests
{
    [Fact]
    public void A_key_at_the_edge_of_a_check_is_not_a_removed_hook()
    {
        var rule = new HookWatchdogRule(10);
        Assert.False(rule.Check(hookEvents: 2, rawEvents: 1, now: 1)); // hook saw down+up, raw saw only down
        Assert.False(rule.Check(hookEvents: 2, rawEvents: 2, now: 2)); // the raw key-up lands in the next check
        Assert.False(rule.Check(hookEvents: 4, rawEvents: 4, now: 3)); // typing again: the hook still works
        Assert.False(rule.Check(hookEvents: 4, rawEvents: 4, now: 4));
    }

    [Fact]
    public void A_straggler_followed_by_a_pause_is_cleared_by_the_next_key()
    {
        var rule = new HookWatchdogRule(10);
        Assert.False(rule.Check(2, 1, 1));
        Assert.False(rule.Check(2, 2, 2)); // suspect
        Assert.False(rule.Check(2, 2, 3)); // nobody types
        Assert.False(rule.Check(4, 4, 4)); // the hook sees the next key: cleared
        Assert.False(rule.Check(4, 5, 5)); // another straggler: suspect again, not yet a reinstall
    }

    [Fact]
    public void Raw_keys_without_hook_keys_in_two_checks_reinstall_the_hook()
    {
        var rule = new HookWatchdogRule(10);
        Assert.False(rule.Check(0, 4, 1));
        Assert.True(rule.Check(0, 8, 2));
    }

    [Fact]
    public void A_pause_between_the_two_checks_still_counts_as_removed()
    {
        var rule = new HookWatchdogRule(10);
        Assert.False(rule.Check(0, 4, 1));
        Assert.False(rule.Check(0, 4, 2));
        Assert.True(rule.Check(0, 6, 3));
    }

    [Fact]
    public void Reinstalls_wait_for_the_cooldown()
    {
        var rule = new HookWatchdogRule(10);
        rule.Check(0, 2, 1);
        Assert.True(rule.Check(0, 4, 2));
        Assert.False(rule.Check(0, 6, 3));
        Assert.False(rule.Check(0, 8, 4)); // still inside the 10 s cooldown
        Assert.True(rule.Check(0, 10, 12));
    }
}

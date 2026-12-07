using Diduny.Win.Core.Calendar;

namespace Diduny.Win.Core.Tests.Calendar;

/// <summary>Spec 12 sections 1.1 and 1.3: the client IDs of the build, the DEV override and the diagnostics line.</summary>
public sealed class CalendarOAuthConfigTests
{
    private static readonly Dictionary<string, string?> Empty = [];

    [Fact]
    public void Empty_values_leave_both_providers_not_set_up()
    {
        var config = CalendarOAuthConfig.Resolve(k => k.Length > 0 ? " " : null, _ => null, readEnvironment: true);
        Assert.False(config.MicrosoftConfigured);
        Assert.False(config.GoogleConfigured);
        Assert.False(config.AnyConfigured);
        Assert.False(config.IsConfigured(CalendarProvider.Microsoft));
    }

    [Fact]
    public void Dev_environment_variables_win_only_in_dev_builds()
    {
        var env = new Dictionary<string, string?>
        {
            [CalendarOAuthConfig.MicrosoftClientIdVariable] = "fake-ms-id",
            [CalendarOAuthConfig.GoogleClientIdVariable] = "fake-google-id",
            [CalendarOAuthConfig.GoogleClientSecretVariable] = "fake-google-secret",
        };
        var dev = CalendarOAuthConfig.Resolve(k => Empty.GetValueOrDefault(k), k => env.GetValueOrDefault(k), readEnvironment: true);
        Assert.True(dev.MicrosoftConfigured);
        Assert.True(dev.GoogleConfigured);
        Assert.Equal("fake-ms-id", dev.MicrosoftClientId);

        var release = CalendarOAuthConfig.Resolve(k => Empty.GetValueOrDefault(k), k => env.GetValueOrDefault(k), readEnvironment: false);
        Assert.False(release.AnyConfigured);
    }

    [Fact]
    public void Build_metadata_configures_and_Google_needs_its_secret()
    {
        var metadata = new Dictionary<string, string?>
        {
            [CalendarOAuthConfig.MicrosoftClientIdMetadata] = "fake-ms-id",
            [CalendarOAuthConfig.GoogleClientIdMetadata] = "fake-google-id",
        };
        var config = CalendarOAuthConfig.Resolve(k => metadata.GetValueOrDefault(k), _ => null, readEnvironment: false);
        Assert.True(config.MicrosoftConfigured);
        Assert.False(config.GoogleConfigured);
    }

    [Fact]
    public void Diagnostics_and_ToString_say_only_configured_or_missing()
    {
        var config = new CalendarOAuthConfig("secret-ms-value", null, null);
        Assert.Equal(
            [new("calendar.microsoft", "configured"), new KeyValuePair<string, string>("calendar.google", "missing")],
            config.DiagnosticsSummary());
        Assert.DoesNotContain("secret-ms-value", config.ToString(), StringComparison.Ordinal);
    }
}

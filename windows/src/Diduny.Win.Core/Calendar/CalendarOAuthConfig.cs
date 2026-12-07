namespace Diduny.Win.Core.Calendar;

/// <summary>
/// The calendar OAuth clients of this build (spec 12 section 1.1) [new for Windows]. A provider without its client ID
/// is "not set up": its Connect button is hidden (section 1.3). Never log the values.
/// OPEN-QUESTION Q50: build-time properties (CI variables, <c>calendar.local.props</c>); DEV builds also read
/// environment variables.
/// </summary>
public sealed record CalendarOAuthConfig(string? MicrosoftClientId, string? GoogleClientId, string? GoogleClientSecret)
{
    /// <summary>Assembly metadata keys that <c>Diduny.Win.csproj</c> writes from the build properties.</summary>
    public const string MicrosoftClientIdMetadata = "Diduny.Calendar.MicrosoftClientId";
    public const string GoogleClientIdMetadata = "Diduny.Calendar.GoogleClientId";
    public const string GoogleClientSecretMetadata = "Diduny.Calendar.GoogleClientSecret";

    /// <summary>DEV-build overrides (spec 12 section 1.1).</summary>
    public const string MicrosoftClientIdVariable = "DIDUNY_MS_CALENDAR_CLIENT_ID";
    public const string GoogleClientIdVariable = "DIDUNY_GOOGLE_CALENDAR_CLIENT_ID";
    public const string GoogleClientSecretVariable = "DIDUNY_GOOGLE_CALENDAR_CLIENT_SECRET";

    public static CalendarOAuthConfig Empty { get; } = new(null, null, null);

    public bool MicrosoftConfigured => !string.IsNullOrWhiteSpace(MicrosoftClientId);

    /// <summary>A Google Desktop client needs its (non-confidential) secret at the token call (Q52), so both values.</summary>
    public bool GoogleConfigured => !string.IsNullOrWhiteSpace(GoogleClientId) && !string.IsNullOrWhiteSpace(GoogleClientSecret);

    public bool AnyConfigured => MicrosoftConfigured || GoogleConfigured;

    public bool IsConfigured(CalendarProvider provider) =>
        provider == CalendarProvider.Microsoft ? MicrosoftConfigured : GoogleConfigured;

    /// <summary>
    /// The build values from <paramref name="metadata"/>; in DEV builds (<paramref name="readEnvironment"/>) a non-empty
    /// environment variable wins. Blank values read as missing.
    /// </summary>
    public static CalendarOAuthConfig Resolve(Func<string, string?> metadata, Func<string, string?> environment, bool readEnvironment)
    {
        string? Value(string metadataKey, string variable)
        {
            if (readEnvironment && Clean(environment(variable)) is { } overridden)
            {
                return overridden;
            }

            return Clean(metadata(metadataKey));
        }

        return new CalendarOAuthConfig(
            Value(MicrosoftClientIdMetadata, MicrosoftClientIdVariable),
            Value(GoogleClientIdMetadata, GoogleClientIdVariable),
            Value(GoogleClientSecretMetadata, GoogleClientSecretVariable));
    }

    /// <summary>What the diagnostics export may say: only configured or missing (section 1.1).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> DiagnosticsSummary() =>
    [
        new("calendar.microsoft", MicrosoftConfigured ? "configured" : "missing"),
        new("calendar.google", GoogleConfigured ? "configured" : "missing"),
    ];

    /// <summary>Never print the IDs or the secret, also not in a debugger or a log of the record.</summary>
    public override string ToString() =>
        $"CalendarOAuthConfig {{ Microsoft = {(MicrosoftConfigured ? "configured" : "missing")}, Google = {(GoogleConfigured ? "configured" : "missing")} }}";

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

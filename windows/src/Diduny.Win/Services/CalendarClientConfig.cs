using System.Reflection;
using Diduny.Win.Core.Calendar;

namespace Diduny.Win.Services;

/// <summary>
/// P7 A (spec 12 section 1.1). Reads the calendar OAuth clients from the assembly metadata that
/// <c>Diduny.Win.csproj</c> writes from the build properties. In DEV builds a non-empty environment variable wins.
/// OPEN-QUESTION Q50. Never log the values; diagnostics say only configured or missing.
/// </summary>
public static class CalendarClientConfig
{
    private static readonly Lazy<CalendarOAuthConfig> Current = new(Load);

    public static CalendarOAuthConfig Value => Current.Value;

    private static CalendarOAuthConfig Load()
    {
        var metadata = typeof(CalendarClientConfig).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .GroupBy(a => a.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal);
#if DEV_BUILD
        const bool readEnvironment = true;
#else
        const bool readEnvironment = false;
#endif
        return CalendarOAuthConfig.Resolve(key => metadata.GetValueOrDefault(key), Environment.GetEnvironmentVariable, readEnvironment);
    }
}

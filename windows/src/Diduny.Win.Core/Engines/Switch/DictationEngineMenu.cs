using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Engines.Switch;

/// <summary>One engine row of the live panel's Engine menu.</summary>
/// <param name="Enabled">False: listed with <see cref="Readiness"/> as the reason.</param>
public sealed record EngineMenuRow(string EngineId, EngineReadiness Readiness, bool Enabled);

// Port of: CommandHome.engineMenu (Diduny/Features/EdgeCommandPanel/EdgeCommandHome.swift) and
// MeetingEngineController.failure(from readiness:) (Diduny/App/MeetingEngineController.swift).
/// <summary>
/// "As in Settings", Cloud, On this PC, "Providers...". An engine that needs a key it has not got, or other hardware,
/// has no row; one that cannot run for another reason is listed disabled with the reason. Apple Speech is dropped
/// (DECISIONS 7).
/// </summary>
public static class DictationEngineMenu
{
    public const string AsInSettingsRowId = "asInSettings";

    public const string ProvidersRowId = "providers";

    public static readonly IReadOnlyList<string> CloudEngines = [MeetingEngineIds.DidunyCloud, MeetingEngineIds.ElevenLabs];

    /// <summary>On this PC, Parakeet V3 is the recommended dictation engine: it comes first.</summary>
    public static readonly IReadOnlyList<string> LocalEngines = [MeetingEngineIds.Parakeet, MeetingEngineIds.Whisper];

    public static IReadOnlyList<EngineMenuRow> Rows(IEnumerable<string> engines, Func<string, EngineReadiness> readiness)
    {
        ArgumentNullException.ThrowIfNull(engines);
        ArgumentNullException.ThrowIfNull(readiness);
        var rows = new List<EngineMenuRow>();
        foreach (var engine in engines)
        {
            var state = readiness(engine);
            switch (state.State)
            {
                case EngineReadinessState.NeedsKey or EngineReadinessState.UnsupportedHardware:
                    break;
                case EngineReadinessState.NoQuota or EngineReadinessState.Unavailable:
                    rows.Add(new EngineMenuRow(engine, state, Enabled: false));
                    break;
                default:
                    // Signed out keeps every engine pickable.
                    rows.Add(new EngineMenuRow(engine, state, Enabled: true));
                    break;
            }
        }

        return rows;
    }

    /// <summary>Readiness to the failure line; null when the engine may connect. Not downloaded is "no model".</summary>
    public static EngineFailure? Failure(EngineReadiness readiness) => readiness?.State switch
    {
        EngineReadinessState.Ready => null,
        EngineReadinessState.NotDownloaded => EngineFailure.NoModel,
        EngineReadinessState.NoQuota => EngineFailure.NoQuota,
        EngineReadinessState.SignedOut => EngineFailure.SignedOut,
        EngineReadinessState.NeedsKey => EngineFailure.NeedsKey,
        _ => EngineFailure.Other,
    };
}

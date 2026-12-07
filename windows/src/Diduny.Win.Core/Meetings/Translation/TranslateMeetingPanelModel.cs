using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Languages;

namespace Diduny.Win.Core.Meetings.Translation;

/// <summary>Resource keys of meeting translation (prefix <c>MeetingTr_</c>, EN and UK in the .resw).</summary>
public static class MeetingTranslationKeys
{
    public const string Tile = "MeetingTr_Tile";
    public const string TileLive = "MeetingTr_TileLive";
    public const string TileAfterStop = "MeetingTr_TileAfterStop";
    public const string Title = "MeetingTr_Title";
    public const string Between = "MeetingTr_Between";
    public const string CaptionLive = "MeetingTr_CaptionLive";
    public const string CaptionAfterStop = "MeetingTr_CaptionAfterStop";
    public const string ShowOriginal = "MeetingTr_ShowOriginal";
    public const string HideOriginal = "MeetingTr_HideOriginal";
    public const string NotLiveStatus = "MeetingTr_NotLiveStatus";
    public const string CalmTitle = "MeetingTr_CalmTitle";
    public const string CalmDetailThisPc = "MeetingTr_CalmDetailThisPc";
    public const string CalmDetailCloud = "MeetingTr_CalmDetailCloud";
    public const string BetweenHeader = "MeetingTr_BetweenHeader";
    public const string OtherLanguages = "MeetingTr_OtherLanguages";
    public const string OtherLanguagesSubline = "MeetingTr_OtherLanguagesSubline";
    public const string GroupCloud = "MeetingTr_GroupCloud";
    public const string GroupThisPc = "MeetingTr_GroupThisPc";
    public const string SublineLive = "MeetingTr_SublineLive";
    public const string SublineAfterStop = "MeetingTr_SublineAfterStop";
    public const string NotDownloaded = "MeetingTr_NotDownloaded";
    public const string SignInToUse = "MeetingTr_SignInToUse";
    public const string QuotaUsedUp = "MeetingTr_QuotaUsedUp";
    public const string NotAvailable = "MeetingTr_NotAvailable";
    public const string NeedsQuota = "MeetingTr_NeedsQuota";
    public const string NeedsSignIn = "MeetingTr_NeedsSignIn";
    public const string Failed = "MeetingTr_Failed";
    public const string StepFailed = "MeetingTr_StepFailed";
    public const string PairChanged = "MeetingTr_PairChanged";
    public const string TrayIdle = "MeetingTr_TrayIdle";
    public const string TrayStop = "MeetingTr_TrayStop";
    public const string TrayProcessing = "MeetingTr_TrayProcessing";
    public const string ModesRow = "MeetingTr_ModesRow";
    public const string ModesCaptionLive = "MeetingTr_ModesCaptionLive";
    public const string ModesCaptionAfterStop = "MeetingTr_ModesCaptionAfterStop";
    public const string ShortcutLabel = "MeetingTr_ShortcutLabel";
}

/// <summary>A language name the UI resolves (Mac <c>Locale.localizedString(forLanguageCode:)</c>).</summary>
public sealed record MeetingTrLanguage(string Code);

/// <summary>An engine name the UI resolves (Diduny Cloud, Whisper, ElevenLabs, Parakeet V3).</summary>
public sealed record MeetingTrEngine(string EngineId);

/// <summary>A resource key and its arguments: strings, numbers, <see cref="MeetingTrLanguage"/>, <see cref="MeetingTrEngine"/>.</summary>
public sealed record MeetingTrText(string Key, IReadOnlyList<object> Args)
{
    public MeetingTrText(string key)
        : this(key, [])
    {
    }

    public bool Equals(MeetingTrText? other) => other is not null && Key == other.Key && Args.SequenceEqual(other.Args);

    public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);
}

// Port of: the Translate meeting part of EngineCaptions (Diduny/Core/Providers/EngineCaptions.swift):
// translateMeetingIsLive, translateMeetingNotLiveStatus, translateMeetingPanelCaption, translateMeetingCalmDetail,
// translateMeetingTileCaption and the meetingTranslation menu subline. Windows has no EngineCapabilities: only Diduny
// Cloud translates live both ways; Whisper and Parakeet run on this PC.
public static class TranslateMeetingCaptions
{
    /// <summary>Only an engine that translates live both ways shows live text in the panel.</summary>
    public static bool IsLive(string engineId) => engineId == MeetingEngineIds.DidunyCloud;

    public static bool RunsOnThisPc(string engineId) => engineId is MeetingEngineIds.Whisper or MeetingEngineIds.Parakeet;

    /// <summary>The panel status without live text (no dot).</summary>
    public static MeetingTrText NotLiveStatus { get; } = new(MeetingTranslationKeys.NotLiveStatus);

    /// <summary>Live, or one direction into the pair's second language after Stop.</summary>
    public static MeetingTrText PanelCaption(string engineId, TranslationLanguagePair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        return IsLive(engineId)
            ? new MeetingTrText(MeetingTranslationKeys.CaptionLive)
            : new MeetingTrText(MeetingTranslationKeys.CaptionAfterStop, [new MeetingTrLanguage(pair.LanguageB)]);
    }

    /// <summary>The calm box line 2 for an engine without live text; null for a live engine.</summary>
    public static MeetingTrText? CalmDetail(string engineId, TranslationLanguagePair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        if (IsLive(engineId))
        {
            return null;
        }

        return new MeetingTrText(
            RunsOnThisPc(engineId) ? MeetingTranslationKeys.CalmDetailThisPc : MeetingTranslationKeys.CalmDetailCloud,
            [new MeetingTrEngine(engineId), new MeetingTrLanguage(pair.LanguageB)]);
    }

    /// <summary>The command home tile caption: "Live · EN ↔ UK" or "After Stop → UK".
    /// OPEN-QUESTION: spec 11 section 4.1 writes "After Stop · EN ↔ UK"; the Mac code and its test give "After Stop → UK".</summary>
    public static MeetingTrText TileCaption(string engineId, TranslationLanguagePair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        return IsLive(engineId)
            ? new MeetingTrText(MeetingTranslationKeys.TileLive, [pair.ShortLabel])
            : new MeetingTrText(MeetingTranslationKeys.TileAfterStop, [pair.LanguageB.ToUpperInvariant()]);
    }

    /// <summary>The caption under the Modes engine field (Mac <c>tSub</c>).</summary>
    public static MeetingTrText Caption(string engineId) =>
        new(IsLive(engineId) ? MeetingTranslationKeys.SublineLive : MeetingTranslationKeys.SublineAfterStop);

    /// <summary>A menu row subline. A model that is not downloaded shows only "Not downloaded, size".
    /// OPEN-QUESTION: the Mac appends the "recommended" note; Windows has no engine notes yet, so none is added.</summary>
    public static MeetingTrText MenuSubline(string engineId, EngineReadiness readiness)
    {
        ArgumentNullException.ThrowIfNull(readiness);
        return readiness.State == EngineReadinessState.NotDownloaded
            ? new MeetingTrText(MeetingTranslationKeys.NotDownloaded, [readiness.DownloadBytes ?? 0L])
            : Caption(engineId);
    }
}

/// <summary>An engine the Translate meeting Engine menu may offer, with whether it can run now.</summary>
public sealed record TranslateMeetingEngineOption(string EngineId, EngineReadiness Readiness)
{
    public TranslateMeetingEngineOption(string engineId)
        : this(engineId, new EngineReadiness(EngineReadinessState.Ready))
    {
    }
}

/// <summary>One menu row. The UI names a pair row from <see cref="Pair"/> and an engine row from <see cref="EngineId"/>;
/// other rows from <see cref="TitleKey"/>.</summary>
public sealed record TranslateMeetingMenuRow(
    string Id,
    string? TitleKey = null,
    MeetingTrText? Subline = null,
    bool IsEnabled = true,
    TranslationLanguagePair? Pair = null,
    string? EngineId = null);

public sealed record TranslateMeetingMenuGroup(string Id, string? HeaderKey, IReadOnlyList<TranslateMeetingMenuRow> Rows);

/// <summary>A picker menu without search (Mac <c>PickerMenuModel</c> with <c>search: .never</c>).</summary>
public sealed record TranslateMeetingMenu(IReadOnlyList<TranslateMeetingMenuGroup> Groups, string? SelectedId)
{
    public bool ShowsSearch => false;
}

// Port of: TranslateMeetingPanelModel (Diduny/Features/DictationOverlay/TranslateMeetingPanelModel.swift)
/// <summary>What the Translate meeting live panel shows. Pure: the panel passes the session's pair, engine and the
/// offered pairs in.</summary>
/// <param name="OfferedPairs">Pairs made from Your languages; empty with fewer than two.</param>
public sealed record TranslateMeetingPanelModel(
    TranslationLanguagePair Pair,
    IReadOnlyList<TranslationLanguagePair> OfferedPairs,
    TranslateMeetingEngineOption Engine,
    IReadOnlyList<TranslateMeetingEngineOption> Engines)
{
    public const string OtherLanguagesRowId = "otherLanguages";

    public static string PairRowId(TranslationLanguagePair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        return $"pair.{pair.LanguageA}-{pair.LanguageB}";
    }

    public bool IsLive => TranslateMeetingCaptions.IsLive(Engine.EngineId);

    /// <summary>"Show original text" exists only with live text (Diduny Cloud).</summary>
    public bool ShowsOriginalLink => IsLive;

    public MeetingTrText Caption => TranslateMeetingCaptions.PanelCaption(Engine.EngineId, Pair);

    public MeetingTrText? CalmDetail => TranslateMeetingCaptions.CalmDetail(Engine.EngineId, Pair);

    /// <summary>The status line without live text; null while live (the panel shows the connection status with its dot).</summary>
    public MeetingTrText? NotLiveStatus => IsLive ? null : TranslateMeetingCaptions.NotLiveStatus;

    /// <summary>The pairs, then "Other languages...". No search.</summary>
    public TranslateMeetingMenu BetweenMenu => new(
        [
            new TranslateMeetingMenuGroup(
                "pairs",
                MeetingTranslationKeys.BetweenHeader,
                [.. OfferedPairs.Select(p => new TranslateMeetingMenuRow(PairRowId(p), Pair: p))]),
            new TranslateMeetingMenuGroup(
                "other",
                null,
                [new TranslateMeetingMenuRow(OtherLanguagesRowId, MeetingTranslationKeys.OtherLanguages, new MeetingTrText(MeetingTranslationKeys.OtherLanguagesSubline))]),
        ],
        OfferedPairs.FirstOrDefault(p => p.HasSameLanguages(Pair)) is { } selected ? PairRowId(selected) : null);

    /// <summary>"Cloud" then "On this PC"; an engine that needs a key or other hardware has no row; one that cannot run
    /// for another reason is disabled with the reason.</summary>
    public TranslateMeetingMenu EngineMenu
    {
        get
        {
            IReadOnlyList<TranslateMeetingMenuRow> Rows(bool thisPc) =>
                [.. Engines.Where(e => TranslateMeetingCaptions.RunsOnThisPc(e.EngineId) == thisPc).Select(Row).OfType<TranslateMeetingMenuRow>()];
            return new TranslateMeetingMenu(
                [
                    new TranslateMeetingMenuGroup("cloud", MeetingTranslationKeys.GroupCloud, Rows(false)),
                    new TranslateMeetingMenuGroup("thisPc", MeetingTranslationKeys.GroupThisPc, Rows(true)),
                ],
                Engine.EngineId);
        }
    }

    /// <summary>The offered pair a Between row stands for; null for "Other languages..." and unknown ids.</summary>
    public TranslationLanguagePair? PairForRowId(string id) => OfferedPairs.FirstOrDefault(p => PairRowId(p) == id);

    private static TranslateMeetingMenuRow? Row(TranslateMeetingEngineOption option)
    {
        var id = option.EngineId;
        return option.Readiness.State switch
        {
            EngineReadinessState.NeedsKey or EngineReadinessState.UnsupportedHardware => null,
            EngineReadinessState.Ready or EngineReadinessState.NotDownloaded =>
                new TranslateMeetingMenuRow(id, Subline: TranslateMeetingCaptions.MenuSubline(id, option.Readiness), EngineId: id),
            EngineReadinessState.SignedOut =>
                new TranslateMeetingMenuRow(id, Subline: new MeetingTrText(MeetingTranslationKeys.SignInToUse), IsEnabled: false, EngineId: id),
            EngineReadinessState.NoQuota =>
                new TranslateMeetingMenuRow(id, Subline: new MeetingTrText(MeetingTranslationKeys.QuotaUsedUp), IsEnabled: false, EngineId: id),
            _ => new TranslateMeetingMenuRow(id, Subline: new MeetingTrText(MeetingTranslationKeys.NotAvailable), IsEnabled: false, EngineId: id),
        };
    }
}

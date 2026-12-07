namespace Diduny.Win.Core.Clipboard;

// Port of: ClipboardRetention (Diduny/Core/Storage/SettingsStorage+Clipboard.swift)
/// <summary>How long the clipboard history keeps an entry. Never: the history is off; what is kept stays until cleared.</summary>
public enum ClipboardRetention
{
    Never,
    OneHour,
    OneDay,
    TwoDays,
    OneWeek,
    OneMonth,
    Forever,
}

public static class ClipboardRetentionExtensions
{
    public static readonly IReadOnlyList<ClipboardRetention> All = Enum.GetValues<ClipboardRetention>();

    /// <summary>Null keeps entries with no time limit.</summary>
    public static TimeSpan? Interval(this ClipboardRetention retention) => retention switch
    {
        ClipboardRetention.OneHour => TimeSpan.FromHours(1),
        ClipboardRetention.OneDay => TimeSpan.FromDays(1),
        ClipboardRetention.TwoDays => TimeSpan.FromDays(2),
        ClipboardRetention.OneWeek => TimeSpan.FromDays(7),
        ClipboardRetention.OneMonth => TimeSpan.FromDays(30),
        _ => null,
    };

    /// <summary>The Mac raw value ("oneWeek").</summary>
    public static string RawValue(this ClipboardRetention retention)
    {
        var name = retention.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    /// <summary>Missing or unknown reads as one week (the Mac default, Q27).</summary>
    public static ClipboardRetention Parse(string? raw) =>
        All.FirstOrDefault(r => r.RawValue() == raw, ClipboardRetention.OneWeek);
}

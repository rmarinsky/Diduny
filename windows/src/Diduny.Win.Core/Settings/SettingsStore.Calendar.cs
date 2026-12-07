using System.Text.Json.Nodes;

namespace Diduny.Win.Core.Settings;

// P7 stream A: the calendar connection blob (spec 12 sections 2.1, 12.2).
public sealed partial class SettingsStore
{
    /// <summary>
    /// The raw <c>calendar.connection.v1</c> value (Mac UserDefaults key). Null when missing. Setting null removes it.
    /// <see cref="Calendar.CalendarConnection"/> owns its shape.
    /// </summary>
    public JsonNode? CalendarConnectionBlob
    {
        get => GetNode(Keys.CalendarConnection);
        set
        {
            SetNode(Keys.CalendarConnection, value?.DeepClone());
        }
    }

    public static partial class Keys
    {
        public const string CalendarConnection = "calendar.connection.v1";
    }
}

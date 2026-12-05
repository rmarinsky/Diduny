using System.Text.Json;

namespace Diduny.Win.Core.Shortcuts;

/// <summary>Reads the v4 defaults from shared/shortcuts.json (embedded), so code and tests take every timing from one file.</summary>
public sealed class ShortcutDefaults
{
    private readonly JsonElement actions;

    private ShortcutDefaults(JsonDocument document)
    {
        Version = document.RootElement.GetProperty("version").GetInt32();
        actions = document.RootElement.GetProperty("actions");
    }

    public static ShortcutDefaults Shared { get; } = Load();

    public int Version { get; }

    public JsonElement? Windows(string actionId)
    {
        foreach (var action in actions.EnumerateArray())
        {
            if (action.GetProperty("id").GetString() == actionId)
            {
                var windows = action.GetProperty("windows");
                return windows.ValueKind == JsonValueKind.Null ? null : windows;
            }
        }

        throw new KeyNotFoundException(actionId);
    }

    public double Seconds(string actionId, string property) =>
        Windows(actionId)!.Value.GetProperty(property).GetInt32() / 1000.0;

    public int Int(string actionId, string property) => Windows(actionId)!.Value.GetProperty(property).GetInt32();

    public IReadOnlyList<string> Keys(string actionId) =>
        [.. Windows(actionId)!.Value.GetProperty("keys").EnumerateArray().Select(k => k.GetString()!)];

    private static ShortcutDefaults Load()
    {
        using var stream = typeof(ShortcutDefaults).Assembly.GetManifestResourceStream("Diduny.shared.shortcuts.json")
            ?? throw new InvalidOperationException("shortcuts.json is not embedded");
        return new ShortcutDefaults(JsonDocument.Parse(stream));
    }
}

namespace Diduny.Win.Core.Typing;

public enum SwitchDirection
{
    Forward,
    Backward,
}

// Port of: LayoutManager.nextLayout(after:direction:) (Packages/PapugaKit/Sources/PapugaKit/Engine/LayoutManager.swift)
public static class LayoutOrder
{
    /// <summary>The layout after (or before) <paramref name="currentId"/> in the system order, wrapping around. Null with
    /// fewer than two layouts or when the current one is not in the list.</summary>
    public static string? NextLayout(IReadOnlyList<string> order, string currentId, SwitchDirection direction)
    {
        ArgumentNullException.ThrowIfNull(order);
        var currentIndex = order.ToList().IndexOf(currentId);
        if (order.Count < 2 || currentIndex < 0)
        {
            return null;
        }

        return direction == SwitchDirection.Forward
            ? order[(currentIndex + 1) % order.Count]
            : order[(currentIndex - 1 + order.Count) % order.Count];
    }
}

/// <summary>Port of: TypingLayoutConversion (PapugaKit). Original and converted text stay in memory only, never in logs.</summary>
public sealed record LayoutConversionResult(string Original, string Converted, string SourceLayoutId, string TargetLayoutId);

// Port of: TypingEngine.layoutConversion(of:) (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingEngine.swift)
public static class LayoutConversion
{
    /// <summary>
    /// Source = the layout that types the most letters (current wins ties), target = the next layout after it, text =
    /// mapped key by key. Null when there is no other layout or a map is missing.
    /// </summary>
    public static LayoutConversionResult? Convert(
        string text,
        IReadOnlyList<string> orderedIds,
        string currentId,
        Func<string, KeyboardLayoutMap?> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        var sourceId = TextSwitchSourceLayout.SourceLayout(
            text,
            orderedIds,
            currentId,
            (character, id) => map(id)?.CanType(character) == true);
        if (LayoutOrder.NextLayout(orderedIds, sourceId, SwitchDirection.Forward) is not { } targetId
            || targetId == sourceId
            || map(sourceId) is not { } source
            || map(targetId) is not { } target)
        {
            return null;
        }

        return new LayoutConversionResult(text, CharacterMapper.Convert(text, source, target), sourceId, targetId);
    }
}

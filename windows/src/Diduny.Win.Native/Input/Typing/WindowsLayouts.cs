using System.Globalization;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Native.Input.Typing;

// Port of: LayoutManager.availableLayouts, getCurrentLayoutID, candidateTargets, switchTo
// (Packages/PapugaKit/Sources/PapugaKit/Engine/LayoutManager.swift). Spec 13 section 5.5, spec 02 section 1.C.
/// <summary>
/// The installed layouts and the switch after a fix. Windows keeps a layout per thread: "current" and the switch both
/// mean the foreground window's thread, never <c>ActivateKeyboardLayout</c> on Diduny's own thread.
/// </summary>
public sealed class WindowsLayouts : ILayouts
{
    /// <summary>Spec 13 section 5.5: check the foreground thread's layout this long after the request, retry once.</summary>
    public static readonly TimeSpan SwitchCheckDelay = TimeSpan.FromMilliseconds(150);

    private readonly Func<IReadOnlyList<string>> order;
    private readonly Func<IReadOnlyCollection<string>> disabled;
    private readonly Func<string, bool> request;
    private readonly Func<string> current;
    private readonly Action<TimeSpan> wait;

    /// <param name="order">The layout order (settings <c>layoutOrder</c>); null: the system order.</param>
    /// <param name="disabled">Layouts the user turned off (<c>disabledLayouts</c>); null: none.</param>
    public WindowsLayouts(Func<IReadOnlyList<string>>? order = null, Func<IReadOnlyCollection<string>>? disabled = null)
        : this(order ?? KeyboardLayouts.Ordered, disabled ?? (() => []), KeyboardLayouts.Request, KeyboardLayouts.Current, Thread.Sleep)
    {
    }

    /// <summary>Tests: the system calls are replaced.</summary>
    internal WindowsLayouts(
        Func<IReadOnlyList<string>> order,
        Func<IReadOnlyCollection<string>> disabled,
        Func<string, bool> request,
        Func<string> current,
        Action<TimeSpan> wait)
    {
        this.order = order;
        this.disabled = disabled;
        this.request = request;
        this.current = current;
        this.wait = wait;
    }

    public IReadOnlyList<LayoutInfo> Available =>
        [.. KeyboardLayouts.Ordered().Select(id => new LayoutInfo(id, LanguageTag(id), KeyboardLayouts.Map(id)))];

    public string CurrentId => current();

    public IReadOnlyList<string> CandidateTargets(string currentId)
    {
        var off = disabled();
        return [.. order().Where(id => !string.Equals(id, currentId, StringComparison.Ordinal) && !off.Contains(id))];
    }

    public bool SwitchTo(string id)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (!request(id))
            {
                continue;
            }

            wait(SwitchCheckDelay);
            if (string.Equals(current(), id, StringComparison.Ordinal))
            {
                return true;
            }
        }

        Log.Input.Warning($"typing layout switch not confirmed");
        return false;
    }

    /// <summary>"uk", "en", … from the HKL's language id (Mac kTISPropertyInputSourceLanguages).</summary>
    public static string LanguageTag(string id)
    {
        var langId = (int)(KeyboardLayouts.Handle(id) & 0xFFFF);
        try
        {
            return CultureInfo.GetCultureInfo(langId).TwoLetterISOLanguageName;
        }
        catch (CultureNotFoundException)
        {
            return string.Empty;
        }
    }
}

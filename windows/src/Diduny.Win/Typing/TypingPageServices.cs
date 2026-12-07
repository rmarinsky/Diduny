using System.Diagnostics;
using Diduny.Win.Core.Typing.Pages;
using Diduny.Win.Main;

namespace Diduny.Win.Typing;

// Port of: TypingEngineHost.State (Diduny/Core/Typing/TypingEngineHost.swift) without papugaRunning (spec 13 section 0.2).
public enum TypingEngineState
{
    Stopped,
    Running,

    /// <summary>The setting is on but the keyboard hook could not be installed.</summary>
    StartFailed,
}

/// <summary>What the Mistyping status rows need from the engine host (spec 13 sections 6.9, 14).</summary>
public interface ITypingEngineStatus
{
    TypingEngineState State { get; }

    /// <summary>The foreground app runs as administrator and Diduny does not: fixes are off there (6.9).</summary>
    bool ElevatedAppInFront { get; }

    /// <summary>Raised when <see cref="State"/> or <see cref="ElevatedAppInFront"/> changed. Any thread.</summary>
    event Action? Changed;

    /// <summary>"Try again": reconcile the engine with the settings.</summary>
    void TryAgain();
}

/// <summary>No engine yet (S2 and S3 bring it; the demo harness): stopped, no elevated app.</summary>
public sealed class NoTypingEngineStatus : ITypingEngineStatus
{
    public TypingEngineState State { get; init; } = TypingEngineState.Stopped;

    public bool ElevatedAppInFront { get; init; }

    public event Action? Changed
    {
        add { }
        remove { }
    }

    public void TryAgain()
    {
    }
}

/// <summary>An app the "Apps where fixes are off" dialog lists: the image name (the id) and the name shown.</summary>
public sealed record TypingApp(string ImageName, string Name);

/// <summary>Everything the P8 pages need beyond <see cref="MainWindowServices"/>. The host fills it once.</summary>
public sealed class TypingPageServices
{
    public required MainWindowServices Main { get; init; }

    public required TypingPageSettings Typing { get; init; }

    // INTEGRATION (P8): S2/S3 pass the engine host's status.
    public ITypingEngineStatus Engine { get; init; } = new NoTypingEngineStatus();

    // INTEGRATION (P8): S5 passes VocabularyStore.PendingCount ("Waiting for you").
    public Func<int> PendingVocabularyCount { get; init; } = () => 0;

    /// <summary>Turning "Add words I keep typing" off deletes the typed-word counters (S5, spec 13 section 11.2).</summary>
    public Action? ClearTypedEvidence { get; init; }

    /// <summary>The decision log for Vocabulary > Decisions.</summary>
    public required ITypingDecisionSource Decisions { get; init; }

    /// <summary>Apps with a window open now (not Diduny), sorted by image name.</summary>
    public Func<IReadOnlyList<TypingApp>> RunningApps { get; init; } = TypingApps.WithWindows;
}

/// <summary>The running apps for the dialog: image name (lowercase), display name from the file's FileDescription.</summary>
public static class TypingApps
{
    public static IReadOnlyList<TypingApp> WithWindows()
    {
        var images = Native.Shell.RunningApps.WithWindows();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.MainWindowHandle == 0 || process.MainModule?.FileName is not { } path)
                    {
                        continue;
                    }

                    var image = Path.GetFileName(path).ToLowerInvariant();
                    if (!names.ContainsKey(image) && FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } description)
                    {
                        names[image] = description.Trim();
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or FileNotFoundException)
                {
                    // Exited, or elevated: the file name stays the name.
                }
            }
        }

        return [.. images.Select(image => new TypingApp(image, names.GetValueOrDefault(image) ?? image))];
    }
}

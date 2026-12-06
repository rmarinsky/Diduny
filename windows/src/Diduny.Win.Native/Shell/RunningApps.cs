using System.Diagnostics;
using Diduny.Win.Native.Input;

namespace Diduny.Win.Native.Shell;

/// <summary>Apps with a window open now, for "Add an app" of the pass-through list: lowercase file names, sorted.</summary>
public static class RunningApps
{
    public static IReadOnlyList<string> WithWindows()
    {
        var own = Environment.ProcessId;
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id != own && process.MainWindowHandle != 0
                        && ForegroundAppWatcher.ProcessFileName(process.MainWindowHandle) is { } name)
                    {
                        names.Add(name);
                    }
                }
                catch (InvalidOperationException)
                {
                    // The process exited meanwhile.
                }
            }
        }

        return [.. names];
    }
}

using Diduny.Win.Core.Meetings.Detection;
using Windows.Win32;
using Windows.Win32.System.Diagnostics.ToolHelp;

namespace Diduny.Win.Native.Meetings;

/// <summary>
/// One Toolhelp snapshot of all processes: PID → parent PID and image file name (no path). Spec 11 section 7.2: maps
/// an audio session or a window to its call client, walks WebView2 children to their app (at most 4 levels) and
/// excludes Diduny's own process tree. Image names stay in memory; they are never logged.
/// </summary>
internal sealed unsafe class ProcessTable
{
    public const int MaxParentWalk = 4;

    private readonly Dictionary<uint, (uint Parent, string Image)> entries;
    private readonly uint own;

    private ProcessTable(Dictionary<uint, (uint Parent, string Image)> entries, uint own)
    {
        this.entries = entries;
        this.own = own;
    }

    public int Count => entries.Count;

    public static ProcessTable Capture()
    {
        var entries = new Dictionary<uint, (uint, string)>();
        using var snapshot = PInvoke.CreateToolhelp32Snapshot_SafeHandle(CREATE_TOOLHELP_SNAPSHOT_FLAGS.TH32CS_SNAPPROCESS, 0);
        if (!snapshot.IsInvalid)
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)sizeof(PROCESSENTRY32W) };
            if (PInvoke.Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    entries[entry.th32ProcessID] = (entry.th32ParentProcessID, entry.szExeFile.ToString());
                }
                while (PInvoke.Process32NextW(snapshot, ref entry));
            }
        }

        return new ProcessTable(entries, (uint)Environment.ProcessId);
    }

    /// <summary>For tests: a table from (pid, parent, image) rows.</summary>
    internal static ProcessTable From(IEnumerable<(uint Pid, uint Parent, string Image)> rows, uint own) =>
        new(rows.ToDictionary(r => r.Pid, r => (r.Parent, r.Image)), own);

    public string? Image(uint pid) => entries.TryGetValue(pid, out var e) ? e.Image : null;

    /// <summary>Diduny itself or a child of it (its mic session during a meeting).</summary>
    public bool IsOwn(uint pid)
    {
        for (var i = 0; i <= MaxParentWalk && pid != 0; i++)
        {
            if (pid == own)
            {
                return true;
            }

            if (!entries.TryGetValue(pid, out var e) || e.Parent == pid)
            {
                return false;
            }

            pid = e.Parent;
        }

        return false;
    }

    /// <summary>The image a session or window counts for: a supported app's own image; a WebView2 child resolves to
    /// the first supported ancestor (new Teams). Null for Diduny's own tree and unknown PIDs.</summary>
    public string? ClientImage(uint pid)
    {
        if (pid == 0 || IsOwn(pid) || Image(pid) is not { } image)
        {
            return null;
        }

        if (CallApps.IsSupported(image) || !string.Equals(image, CallApps.WebView2, StringComparison.OrdinalIgnoreCase))
        {
            return image;
        }

        var current = pid;
        for (var i = 0; i < MaxParentWalk; i++)
        {
            if (!entries.TryGetValue(current, out var e) || e.Parent == 0 || e.Parent == current)
            {
                break;
            }

            current = e.Parent;
            if (Image(current) is { } parent && CallApps.IsSupported(parent))
            {
                return parent;
            }
        }

        return image;
    }
}

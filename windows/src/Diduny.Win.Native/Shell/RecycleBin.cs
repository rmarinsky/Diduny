using Windows.Win32;
using Windows.Win32.UI.Shell;

namespace Diduny.Win.Native.Shell;

/// <summary>
/// Moves files to the Recycle Bin (OPEN-QUESTIONS Q12: a deleted recording goes to the Recycle Bin on Windows) with
/// <c>SHFileOperation(FO_DELETE, FOF_ALLOWUNDO)</c>, silently: no confirmation, no progress, no error UI.
/// </summary>
public static unsafe class RecycleBin
{
    /// <summary>FO_DELETE from shellapi.h.</summary>
    private const uint FoDelete = 3;

    /// <summary>
    /// Sends the existing files among <paramref name="paths"/> to the Recycle Bin. Missing files are skipped.
    /// Returns false when Windows refused the operation or the user aborted it; then the files may still exist.
    /// </summary>
    public static bool Send(IEnumerable<string> paths)
    {
        var existing = paths.Where(File.Exists).Select(Path.GetFullPath).ToList();
        if (existing.Count == 0)
        {
            return true;
        }

        // pFrom is a list of paths, each ends with a NUL, the list ends with one more NUL.
        var from = string.Join('\0', existing) + "\0\0";
        fixed (char* pFrom = from)
        {
            var op = new SHFILEOPSTRUCTW
            {
                wFunc = FoDelete,
                pFrom = pFrom,
                fFlags = (ushort)(FILEOPERATION_FLAGS.FOF_ALLOWUNDO | FILEOPERATION_FLAGS.FOF_NOCONFIRMATION
                    | FILEOPERATION_FLAGS.FOF_SILENT | FILEOPERATION_FLAGS.FOF_NOERRORUI),
            };
            var result = PInvoke.SHFileOperation(ref op);
            return result == 0 && !op.fAnyOperationsAborted;
        }
    }
}

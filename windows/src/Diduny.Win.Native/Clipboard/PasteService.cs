using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Diduny.Win.Native.Input;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Threading;

namespace Diduny.Win.Native.Clipboard;

public enum PasteResult
{
    Pasted,

    /// <summary>The window in front changed since Stop; the text stays on the clipboard.</summary>
    ForegroundChanged,

    /// <summary>The target runs at a higher integrity level (UIPI): copy only, show the toast.</summary>
    CopiedOnlyElevated,

    ClipboardFailed,
    SendInputFailed,
}

/// <summary>Port of ClipboardService.paste(expectedProcessIdentifier:) with the Windows rules of spec 01 section 3.4.</summary>
public static class PasteService
{
    /// <summary>Port of pasteReadinessDelayNanoseconds (15 ms).</summary>
    public static readonly TimeSpan PasteReadinessDelay = TimeSpan.FromMilliseconds(15);

    /// <summary>The process ID of the window in front (taken at Stop).</summary>
    public static unsafe uint ForegroundProcessId()
    {
        var hwnd = PInvoke.GetForegroundWindow();
        uint pid = 0;
        _ = PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        return pid;
    }

    /// <summary>Copies <paramref name="text"/> (excluded from clipboard history) and pastes it with Ctrl+V into
    /// the window in front, if that window still belongs to <paramref name="expectedProcessId"/>.</summary>
    public static async Task<PasteResult> CopyAndPasteAsync(string text, uint expectedProcessId)
    {
        if (!ClipboardWriter.SetText(text))
        {
            return PasteResult.ClipboardFailed;
        }

        await Task.Delay(PasteReadinessDelay).ConfigureAwait(false);

        var pid = ForegroundProcessId();
        if (pid != expectedProcessId)
        {
            Log.Clipboard.Info($"paste skipped: foreground changed");
            return PasteResult.ForegroundChanged;
        }

        if (!CanSendInputTo(pid))
        {
            Log.Clipboard.Info($"paste skipped: target is elevated, copy only");
            return PasteResult.CopiedOnlyElevated;
        }

        return InputInjector.SendCtrlV() ? PasteResult.Pasted : PasteResult.SendInputFailed;
    }

    /// <summary>UIPI: input reaches the target only when its integrity level is not above ours. A token that cannot
    /// be opened counts as higher (spec 01 section 3.4 step 3).</summary>
    public static bool CanSendInputTo(uint processId)
    {
        var target = IntegrityLevelOf(processId);
        var own = IntegrityLevelOf((uint)Environment.ProcessId);
        return target is uint t && own is uint o && t <= o;
    }

    public static unsafe uint? IntegrityLevelOf(uint processId)
    {
        using var process = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process.IsInvalid)
        {
            return null;
        }

        if (!PInvoke.OpenProcessToken(process, TOKEN_ACCESS_MASK.TOKEN_QUERY, out var token))
        {
            return null;
        }

        using (token)
        {
            PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenIntegrityLevel, null, 0, out var size);
            if (size == 0)
            {
                return null;
            }

            var buffer = stackalloc byte[(int)size];
            if (!PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenIntegrityLevel, buffer, size, out _))
            {
                return null;
            }

            var label = (TOKEN_MANDATORY_LABEL*)buffer;
            var sid = label->Label.Sid;
            var count = *PInvoke.GetSidSubAuthorityCount(sid);
            return *PInvoke.GetSidSubAuthority(sid, (uint)(count - 1));
        }
    }

    internal static int LastError => Marshal.GetLastPInvokeError();
}

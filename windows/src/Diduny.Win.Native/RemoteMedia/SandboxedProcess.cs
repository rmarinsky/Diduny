using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Logging;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.Security.Authorization;
using Windows.Win32.System.JobObjects;
using Windows.Win32.System.Threading;

namespace Diduny.Win.Native.RemoteMedia;

/// <summary>The output of a sandboxed run. Never logged: it holds titles and URLs.</summary>
public sealed record SandboxResult(int ExitCode, byte[] StandardOutput, string StandardError);

/// <summary>
/// Runs yt-dlp (and QuickJS, its child) in the Windows sandbox of spec 14 section 7.3 (Q95), the counterpart of the Mac
/// <c>sandbox-exec</c> launcher: a Job object (kill on close, die on unhandled exception, at most
/// <see cref="ActiveProcessLimit"/> processes), a low-integrity copy of the caller's token (no writes outside
/// low-labelled folders), a work folder with a low label, a minimal environment (<c>SystemRoot</c>, <c>TEMP</c> =
/// <c>TMP</c> = the work folder, <c>PYTHONUTF8=1</c>, <c>PATH=%SystemRoot%\System32</c>), no window, and only the
/// three pipe handles inherited. Arguments are quoted per the MSVCRT rules, never passed to a shell. stdout and stderr
/// are read on two tasks in 64 KB chunks; lines go to the progress callback. Cancel terminates the job. Only the exit
/// code is logged. Unlike the Mac this does not block network or reads (Q95).
/// </summary>
public sealed class SandboxedProcess
{
    public const int DefaultActiveProcessLimit = 4;
    private const string LowIntegritySid = "S-1-16-4096";
    private const string LowLabelSddl = "S:(ML;OICI;NW;;;LW)";
    private const uint SeGroupIntegrity = 0x20;
    private const int ChunkBytes = 64 * 1024;

    /// <summary>Most processes in the job at once (yt-dlp, QuickJS and headroom).</summary>
    public int ActiveProcessLimit { get; init; } = DefaultActiveProcessLimit;

    /// <summary>Tests only: false runs at the caller's integrity level.</summary>
    internal bool LowIntegrity { get; init; } = true;

    /// <summary>Gives the work folder the low mandatory label, so a low-integrity process can write in it.</summary>
    public static unsafe void SetLowIntegrityLabel(string directory)
    {
        if (!PInvoke.ConvertStringSecurityDescriptorToSecurityDescriptor(LowLabelSddl, PInvoke.SDDL_REVISION_1, out var descriptor, out _))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        try
        {
            BOOL present;
            BOOL defaulted;
            ACL* sacl;
            if (!PInvoke.GetSecurityDescriptorSacl(descriptor, &present, &sacl, &defaulted))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            WIN32_ERROR result;
            fixed (char* name = directory)
            {
                result = PInvoke.SetNamedSecurityInfo(name, SE_OBJECT_TYPE.SE_FILE_OBJECT, OBJECT_SECURITY_INFORMATION.LABEL_SECURITY_INFORMATION, default, default, null, sacl);
            }

            if (result != WIN32_ERROR.NO_ERROR)
            {
                throw new Win32Exception((int)result);
            }
        }
        finally
        {
            PInvoke.LocalFree((HLOCAL)descriptor.Value);
        }
    }

    /// <summary>
    /// Runs <paramref name="executable"/> in <paramref name="workDirectory"/> (created and labelled here, not deleted).
    /// Throws <see cref="RemoteMediaException"/> (<c>RuntimeUnavailable</c>) when the process cannot start, and
    /// <see cref="OperationCanceledException"/> after a cancel (the job is terminated first).
    /// </summary>
    public Task<SandboxResult> RunAsync(string executable, IReadOnlyList<string> arguments, string workDirectory, Action<string>? onLine, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(workDirectory);
        if (LowIntegrity)
        {
            SetLowIntegrityLabel(workDirectory);
        }

        return Task.Run(() => Run(executable, arguments, workDirectory, onLine, cancellationToken), CancellationToken.None);
    }

    private SandboxResult Run(string executable, IReadOnlyList<string> arguments, string workDirectory, Action<string>? onLine, CancellationToken cancellationToken)
    {
        using var job = CreateJob();
        using var started = Start(executable, arguments, workDirectory, job);
        var lineLock = new object();
        Action<string>? lines = onLine is null ? null : line =>
        {
            lock (lineLock)
            {
                onLine(line);
            }
        };
        var stdoutTask = Task.Factory.StartNew(() => ReadAll(started.StandardOutput, lines), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var stderrTask = Task.Factory.StartNew(() => ReadAll(started.StandardError, lines), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        using (cancellationToken.Register(() => PInvoke.TerminateJobObject(job, 1)))
        {
            PInvoke.WaitForSingleObject(started.Process, uint.MaxValue);
        }

        uint exitCode;
        PInvoke.GetExitCodeProcess(started.Process, out exitCode);

        // A child that outlived yt-dlp still holds the pipes: end the job so the readers finish.
        PInvoke.TerminateJobObject(job, 1);
        var output = stdoutTask.GetAwaiter().GetResult();
        var error = stderrTask.GetAwaiter().GetResult();
        cancellationToken.ThrowIfCancellationRequested();
        Log.App.Info($"remote media extractor exited code={(int)exitCode}");
        return new SandboxResult((int)exitCode, output, Encoding.UTF8.GetString(error));
    }

    private unsafe SafeFileHandle CreateJob()
    {
        var job = PInvoke.CreateJobObject(null, (string?)null);
        if (job.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        var info = default(JOBOBJECT_EXTENDED_LIMIT_INFORMATION);
        info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            | JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION
            | JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_ACTIVE_PROCESS;
        info.BasicLimitInformation.ActiveProcessLimit = (uint)ActiveProcessLimit;
        if (!PInvoke.SetInformationJobObject((HANDLE)job.DangerousGetHandle(), JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation, &info, (uint)sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)))
        {
            var error = Marshal.GetLastPInvokeError();
            job.Dispose();
            throw new Win32Exception(error);
        }

        return job;
    }

    private unsafe Started Start(string executable, IReadOnlyList<string> arguments, string workDirectory, SafeFileHandle job)
    {
        var commandLine = BuildCommandLine(executable, arguments);
        var environment = BuildEnvironment(workDirectory);
        var (stdinRead, stdinWrite) = CreatePipe(parentReads: false);
        var (stdoutRead, stdoutWrite) = CreatePipe(parentReads: true);
        var (stderrRead, stderrWrite) = CreatePipe(parentReads: true);
        HANDLE token = default;
        try
        {
            token = LowIntegrity ? CreateLowIntegrityToken() : default;

            nuint attributeSize = 0;
            PInvoke.InitializeProcThreadAttributeList(default, 1, 0, &attributeSize);
            var attributeBuffer = new byte[(int)attributeSize];
            fixed (byte* attributes = attributeBuffer)
            {
                var list = (LPPROC_THREAD_ATTRIBUTE_LIST)attributes;
                if (!PInvoke.InitializeProcThreadAttributeList(list, 1, 0, &attributeSize))
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }

                try
                {
                    var inherited = stackalloc HANDLE[3];
                    inherited[0] = (HANDLE)stdinRead.DangerousGetHandle();
                    inherited[1] = (HANDLE)stdoutWrite.DangerousGetHandle();
                    inherited[2] = (HANDLE)stderrWrite.DangerousGetHandle();
                    if (!PInvoke.UpdateProcThreadAttribute(list, 0, PInvoke.PROC_THREAD_ATTRIBUTE_HANDLE_LIST, inherited, (nuint)(sizeof(HANDLE) * 3), null, (nuint*)null))
                    {
                        throw new Win32Exception(Marshal.GetLastPInvokeError());
                    }

                    var startup = default(STARTUPINFOEXW);
                    startup.StartupInfo.cb = (uint)sizeof(STARTUPINFOEXW);
                    startup.StartupInfo.dwFlags = STARTUPINFOW_FLAGS.STARTF_USESTDHANDLES;
                    startup.StartupInfo.hStdInput = inherited[0];
                    startup.StartupInfo.hStdOutput = inherited[1];
                    startup.StartupInfo.hStdError = inherited[2];
                    startup.lpAttributeList = list;

                    var flags = PROCESS_CREATION_FLAGS.CREATE_SUSPENDED | PROCESS_CREATION_FLAGS.CREATE_NO_WINDOW
                        | PROCESS_CREATION_FLAGS.CREATE_UNICODE_ENVIRONMENT | PROCESS_CREATION_FLAGS.EXTENDED_STARTUPINFO_PRESENT;
                    var processInfo = default(PROCESS_INFORMATION);
                    BOOL created;
                    fixed (char* command = commandLine)
                    fixed (char* env = environment)
                    fixed (char* directory = workDirectory)
                    {
                        created = LowIntegrity
                            ? PInvoke.CreateProcessAsUser(token, null, command, null, null, true, flags, env, directory, &startup.StartupInfo, &processInfo)
                            : PInvoke.CreateProcess(null, command, null, null, true, flags, env, directory, &startup.StartupInfo, &processInfo);
                    }

                    if (!created)
                    {
                        Log.App.Warning($"remote media extractor did not start error={Marshal.GetLastPInvokeError()}");
                        throw new RemoteMediaException(RemoteMediaFailure.RuntimeUnavailable);
                    }

                    if (!PInvoke.AssignProcessToJobObject(job, new SafeFileHandle(processInfo.hProcess, ownsHandle: false)))
                    {
                        var error = Marshal.GetLastPInvokeError();
                        PInvoke.TerminateProcess(processInfo.hProcess, 1);
                        PInvoke.CloseHandle(processInfo.hThread);
                        PInvoke.CloseHandle(processInfo.hProcess);
                        throw new Win32Exception(error);
                    }

                    _ = PInvoke.ResumeThread(processInfo.hThread);
                    PInvoke.CloseHandle(processInfo.hThread);
                    return new Started(new SafeFileHandle(processInfo.hProcess, ownsHandle: true), stdoutRead, stderrRead);
                }
                finally
                {
                    PInvoke.DeleteProcThreadAttributeList(list);
                }
            }
        }
        catch
        {
            stdoutRead.Dispose();
            stderrRead.Dispose();
            throw;
        }
        finally
        {
            // The child has its own copies now.
            stdinRead.Dispose();
            stdinWrite.Dispose();
            stdoutWrite.Dispose();
            stderrWrite.Dispose();
            if (!token.IsNull)
            {
                PInvoke.CloseHandle(token);
            }
        }
    }

    private static unsafe HANDLE CreateLowIntegrityToken()
    {
        if (!PInvoke.OpenProcessToken(PInvoke.GetCurrentProcess_SafeHandle(), TOKEN_ACCESS_MASK.TOKEN_DUPLICATE | TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_ASSIGN_PRIMARY | TOKEN_ACCESS_MASK.TOKEN_ADJUST_DEFAULT, out var current))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        using (current)
        {
            HANDLE low;
            if (!PInvoke.DuplicateTokenEx((HANDLE)current.DangerousGetHandle(), 0, null, SECURITY_IMPERSONATION_LEVEL.SecurityImpersonation, TOKEN_TYPE.TokenPrimary, &low))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            if (!PInvoke.ConvertStringSidToSid(LowIntegritySid, out var sid))
            {
                var error = Marshal.GetLastPInvokeError();
                PInvoke.CloseHandle(low);
                throw new Win32Exception(error);
            }

            try
            {
                var label = default(TOKEN_MANDATORY_LABEL);
                label.Label.Sid = sid;
                label.Label.Attributes = SeGroupIntegrity;
                var size = (uint)(sizeof(TOKEN_MANDATORY_LABEL) + PInvoke.GetLengthSid(sid));
                if (!PInvoke.SetTokenInformation(low, TOKEN_INFORMATION_CLASS.TokenIntegrityLevel, &label, size))
                {
                    var error = Marshal.GetLastPInvokeError();
                    PInvoke.CloseHandle(low);
                    throw new Win32Exception(error);
                }

                return low;
            }
            finally
            {
                PInvoke.LocalFree((HLOCAL)sid.Value);
            }
        }
    }

    private static unsafe (SafeFileHandle Read, SafeFileHandle Write) CreatePipe(bool parentReads)
    {
        var security = new SECURITY_ATTRIBUTES { nLength = (uint)sizeof(SECURITY_ATTRIBUTES), bInheritHandle = true };
        HANDLE read;
        HANDLE write;
        if (!PInvoke.CreatePipe(&read, &write, &security, 0))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        // Only the child's end is inheritable.
        PInvoke.SetHandleInformation(parentReads ? read : write, (uint)HANDLE_FLAGS.HANDLE_FLAG_INHERIT, 0);
        return (new SafeFileHandle(read, ownsHandle: true), new SafeFileHandle(write, ownsHandle: true));
    }

    private static byte[] ReadAll(SafeFileHandle handle, Action<string>? onLine)
    {
        using var stream = new FileStream(handle, FileAccess.Read, 1, isAsync: false);
        using var result = new MemoryStream();
        var pending = new List<byte>();
        var buffer = new byte[ChunkBytes];
        while (true)
        {
            int read;
            try
            {
                read = stream.Read(buffer, 0, buffer.Length);
            }
            catch (IOException)
            {
                break; // broken pipe: the writer is gone
            }

            if (read <= 0)
            {
                break;
            }

            result.Write(buffer, 0, read);
            if (onLine is null)
            {
                continue;
            }

            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == (byte)'\n')
                {
                    onLine(Encoding.UTF8.GetString([.. pending]).TrimEnd('\r'));
                    pending.Clear();
                }
                else
                {
                    pending.Add(buffer[i]);
                }
            }
        }

        if (onLine is not null && pending.Count > 0)
        {
            onLine(Encoding.UTF8.GetString([.. pending]));
        }

        return result.ToArray();
    }

    /// <summary>The environment block: sorted <c>NAME=value</c> entries, each ended by a NUL, then one more NUL.</summary>
    internal static string BuildEnvironment(string workDirectory)
    {
        var systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        var values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = Path.Combine(systemRoot, "System32"),
            ["PYTHONUTF8"] = "1",
            ["SystemRoot"] = systemRoot,
            ["TEMP"] = workDirectory,
            ["TMP"] = workDirectory,
        };
        var builder = new StringBuilder();
        foreach (var (name, value) in values)
        {
            builder.Append(name).Append('=').Append(value).Append('\0');
        }

        return builder.Append('\0').ToString();
    }

    /// <summary>The command line for CreateProcess: each argument quoted per the MSVCRT rules (as .NET PasteArguments).</summary>
    internal static string BuildCommandLine(string executable, IReadOnlyList<string> arguments)
    {
        var builder = new StringBuilder();
        Append(builder, executable);
        foreach (var argument in arguments)
        {
            builder.Append(' ');
            Append(builder, argument);
        }

        return builder.Append('\0').ToString();
    }

    private static void Append(StringBuilder builder, string argument)
    {
        if (argument.Length != 0 && !argument.Any(c => char.IsWhiteSpace(c) || c == '"'))
        {
            builder.Append(argument);
            return;
        }

        builder.Append('"');
        var index = 0;
        while (index < argument.Length)
        {
            var c = argument[index++];
            if (c == '\\')
            {
                var backslashes = 1;
                while (index < argument.Length && argument[index] == '\\')
                {
                    index++;
                    backslashes++;
                }

                if (index == argument.Length)
                {
                    builder.Append('\\', backslashes * 2);
                }
                else if (argument[index] == '"')
                {
                    builder.Append('\\', (backslashes * 2) + 1).Append('"');
                    index++;
                }
                else
                {
                    builder.Append('\\', backslashes);
                }

                continue;
            }

            if (c == '"')
            {
                builder.Append('\\').Append('"');
                continue;
            }

            builder.Append(c);
        }

        builder.Append('"');
    }

    private sealed class Started(SafeFileHandle process, SafeFileHandle standardOutput, SafeFileHandle standardError) : IDisposable
    {
        public SafeFileHandle Process { get; } = process;

        public SafeFileHandle StandardOutput { get; } = standardOutput;

        public SafeFileHandle StandardError { get; } = standardError;

        public void Dispose() => Process.Dispose();
    }
}

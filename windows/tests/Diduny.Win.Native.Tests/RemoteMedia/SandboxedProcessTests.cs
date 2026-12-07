using System.Diagnostics;
using Diduny.Win.Core.Batches;
using Diduny.Win.Native.RemoteMedia;

namespace Diduny.Win.Native.Tests.RemoteMedia;

// Spec 14 section 7.9: the Windows sandbox test that replaces the Mac test_jsRuntimeRunsWithoutFileWritesOrChildProcesses.
// cmd.exe stands in for QuickJS, as /bin/bash does on the Mac. The "outside" folder is a normal (medium-integrity)
// temp folder instead of the real Desktop, so a failing test never leaves a file in the user's profile.
public sealed class SandboxedProcessTests : IDisposable
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
    private readonly string root = Path.Combine(Path.GetTempPath(), "DidunySandbox-" + Guid.NewGuid().ToString("N"));

    public SandboxedProcessTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        Directory.Delete(root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private string Work => Path.Combine(root, "work");

    [Fact]
    public async Task Runtime_writes_only_in_the_work_folder_and_starts_no_child_beyond_the_cap()
    {
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(outside);
        var inside = Path.Combine(Work, "ok.txt");
        var written = Path.Combine(outside, "x.txt");
        var script = $"echo ok>{inside} & echo x>{written} & {Cmd} /d /c echo child & echo done";

        var result = await new SandboxedProcess { ActiveProcessLimit = 1 }.RunAsync(Cmd, ["/d", "/c", script], Work, null, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(inside), "the low-labelled work folder is writable");
        Assert.False(File.Exists(written), "a medium-integrity folder is not writable at low integrity");
        var output = System.Text.Encoding.UTF8.GetString(result.StandardOutput);
        Assert.DoesNotContain("child", output, StringComparison.Ordinal);
        Assert.Contains("done", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Default_cap_lets_yt_dlp_start_its_javascript_runtime()
    {
        var result = await new SandboxedProcess().RunAsync(Cmd, ["/d", "/c", $"{Cmd} /d /c echo child"], Work, null, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("child", System.Text.Encoding.UTF8.GetString(result.StandardOutput), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Environment_is_minimal()
    {
        var result = await new SandboxedProcess().RunAsync(Cmd, ["/d", "/c", "set"], Work, null, TestContext.Current.CancellationToken);
        var lines = System.Text.Encoding.UTF8.GetString(result.StandardOutput).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Contains("TEMP=" + Work, lines);
        Assert.Contains("TMP=" + Work, lines);
        Assert.Contains("PYTHONUTF8=1", lines);
        Assert.Contains("PATH=" + Environment.SystemDirectory, lines, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(lines, l => l.StartsWith("USERPROFILE=", StringComparison.OrdinalIgnoreCase) || l.StartsWith("APPDATA=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Lines_from_both_streams_reach_the_progress_callback_and_the_exit_code_is_kept()
    {
        var lines = new List<string>();
        var result = await new SandboxedProcess().RunAsync(Cmd, ["/d", "/c", "echo diduny-progress:1:2:3& echo diduny-progress:4:NA:5 1>&2& exit 3"], Work, lines.Add, TestContext.Current.CancellationToken);

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("diduny-progress:1:2:3", lines);
        Assert.Contains(lines, l => l.StartsWith("diduny-progress:4:NA:5", StringComparison.Ordinal));
        Assert.Contains("diduny-progress:4:NA:5", result.StandardError, StringComparison.Ordinal);
    }

    // Spec 14 section 19.3: cancel leaves no process of the job behind.
    [Fact]
    public async Task Cancel_terminates_the_job_with_its_children()
    {
        var before = Process.GetProcessesByName("PING").Select(p => p.Id).ToHashSet();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var run = new SandboxedProcess().RunAsync(Cmd, ["/d", "/c", $"{Cmd} /d /c ping -n 60 127.0.0.1"], Work, null, cancel.Token);
        int[] started = [];
        for (var i = 0; i < 200 && started.Length == 0; i++)
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
            started = [.. Process.GetProcessesByName("PING").Select(p => p.Id).Where(id => !before.Contains(id))];
        }

        Assert.NotEmpty(started);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(Process.GetProcessesByName("PING"), p => started.Contains(p.Id));
    }

    [Fact]
    public async Task Missing_runtime_is_runtime_unavailable()
    {
        var error = await Assert.ThrowsAsync<RemoteMediaException>(() => new SandboxedProcess().RunAsync(Path.Combine(root, "missing.exe"), [], Work, null, TestContext.Current.CancellationToken));
        Assert.Equal(RemoteMediaFailure.RuntimeUnavailable, error.Failure);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("two words", "\"two words\"")]
    [InlineData("", "\"\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData(@"C:\dir with space\", "\"C:\\dir with space\\\\\"")]
    [InlineData(@"a\\b", @"a\\b")]
    [InlineData("quickjs:C:\\x y\\qjs.exe", "\"quickjs:C:\\x y\\qjs.exe\"")]
    public void Arguments_are_quoted_for_the_msvcrt_parser(string argument, string expected)
    {
        Assert.Equal("app.exe " + expected + "\0", SandboxedProcess.BuildCommandLine("app.exe", [argument]));
    }

    [Fact]
    public void Quoted_arguments_split_back_to_the_same_values()
    {
        // The MSVCRT split (yt-dlp is a Python exe that parses its command line this way).
        var line = SandboxedProcess.BuildCommandLine("app.exe", ["a b", "c\"d", @"e\", "$(x) & y"]).TrimEnd('\0');
        Assert.Equal(["app.exe", "a b", "c\"d", @"e\", "$(x) & y"], CommandLineToArgs(line));
    }

    private static string[] CommandLineToArgs(string line)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        var any = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\\')
            {
                var count = 0;
                while (i < line.Length && line[i] == '\\')
                {
                    count++;
                    i++;
                }

                if (i < line.Length && line[i] == '"')
                {
                    current.Append('\\', count / 2);
                    if (count % 2 == 1)
                    {
                        current.Append('"');
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }

                    any = true;
                }
                else
                {
                    current.Append('\\', count);
                    i--;
                }

                any = true;
                continue;
            }

            if (c == '"')
            {
                inQuotes = !inQuotes;
                any = true;
            }
            else if (c == ' ' && !inQuotes)
            {
                if (any)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    any = false;
                }
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }

        if (any)
        {
            result.Add(current.ToString());
        }

        return [.. result];
    }
}

using System.Text;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.RemoteMedia;

namespace Diduny.Win.Native.RemoteMedia;

/// <summary>
/// The smoke check of a new runtime (spec 14 section 7.3), in the same sandbox as the real runs:
/// <c>yt-dlp --version</c> prints the manifest version, and <c>qjs -e "print(6*7)"</c> prints 42.
/// </summary>
public sealed class SandboxedRuntimeSmokeCheck(string? temporaryDirectory = null) : IRemoteMediaRuntimeSmokeCheck
{
    private readonly string temporaryRoot = temporaryDirectory ?? ImportedMediaRules.DefaultTemporaryDirectory;

    public async Task<bool> CheckAsync(RemoteMediaRuntimePaths runtime, CancellationToken cancellationToken)
    {
        var ytdlp = await RunAsync(runtime.YtDlp, ["--no-config", "--version"], cancellationToken).ConfigureAwait(false);
        var qjs = await RunAsync(runtime.QuickJs, ["-e", "print(6*7)"], cancellationToken).ConfigureAwait(false);
        var passed = ytdlp == runtime.YtDlpVersion && qjs == "42";
        Log.App.Info($"remote media smoke check ytdlp={ytdlp == runtime.YtDlpVersion} qjs={qjs == "42"}");
        return passed;
    }

    private async Task<string?> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var work = Path.Combine(temporaryRoot, "extractor-" + Guid.NewGuid().ToString("D"));
        try
        {
            var result = await new SandboxedProcess().RunAsync(executable, arguments, work, null, cancellationToken).ConfigureAwait(false);
            return result.ExitCode == 0 ? Encoding.UTF8.GetString(result.StandardOutput).Trim() : null;
        }
        catch (RemoteMediaException)
        {
            return null;
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.App.Warning($"smoke check folder stays {Log.Error(ex)}");
            }
        }
    }
}

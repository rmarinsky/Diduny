using System.IO.Pipes;
using System.Text;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Services;

/// <summary>
/// One running Diduny per channel and user session: a named mutex, and a named pipe (current user only) on which a
/// second launch sends its <c>diduny://</c> link, or an empty line to just show the main window.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly string pipeName;
    private readonly CancellationTokenSource stop = new();

    private SingleInstance(AppChannel channel, string? suffix)
    {
        var name = suffix is null ? $"Diduny-{channel.HeaderValue()}" : $"Diduny-{channel.HeaderValue()}-{suffix}";
        mutex = new Mutex(initiallyOwned: true, $@"Local\{name}-instance", out var createdNew);
        IsFirst = createdNew;
        pipeName = $"{name}-{Environment.UserName}-activate";
    }

    public bool IsFirst { get; }

    /// <summary><paramref name="suffix"/>: a separate instance name (the isolated panel demo).</summary>
    public static SingleInstance Acquire(AppChannel channel, string? suffix = null) => new(channel, suffix);

    /// <summary>Second launch: hands the link (or nothing) to the first instance. Gives up after 3 s.</summary>
    public void SignalFirst(string? link)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            var bytes = Encoding.UTF8.GetBytes((link ?? string.Empty) + "\n");
            client.Write(bytes);
            client.Flush();
        }
        catch (Exception ex) when (ex is TimeoutException or IOException)
        {
            Log.App.Warning($"single instance signal failed {Log.Error(ex)}");
        }
    }

    /// <summary>Calls <paramref name="onActivate"/> on a pool thread with the link (null for a plain launch).</summary>
    public void Listen(Action<string?> onActivate) => _ = Task.Run(() => ListenAsync(onActivate));

    private async Task ListenAsync(Action<string?> onActivate)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop.Token);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var line = await reader.ReadLineAsync(stop.Token);
                onActivate(string.IsNullOrEmpty(line) ? null : line);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException ex)
            {
                Log.App.Warning($"single instance pipe failed {Log.Error(ex)}");
            }
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        if (IsFirst)
        {
            mutex.ReleaseMutex();
        }

        mutex.Dispose();
        stop.Dispose();
    }
}

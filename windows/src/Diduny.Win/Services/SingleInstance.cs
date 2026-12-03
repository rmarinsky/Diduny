using Diduny.Win.Core.Settings;

namespace Diduny.Win.Services;

/// <summary>One running Diduny per channel and user session: a named mutex, and a named event that asks the first
/// instance to show its main window.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle activate;
    private RegisteredWaitHandle? registration;

    private SingleInstance(AppChannel channel)
    {
        var name = $@"Local\Diduny-{channel.HeaderValue()}";
        mutex = new Mutex(initiallyOwned: true, name + "-instance", out var createdNew);
        IsFirst = createdNew;
        activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-activate");
    }

    public bool IsFirst { get; }

    public static SingleInstance Acquire(AppChannel channel) => new(channel);

    public void SignalFirst() => activate.Set();

    /// <summary>Calls <paramref name="onActivate"/> (on a pool thread) each time a second launch signals.</summary>
    public void Listen(Action onActivate) =>
        registration = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => onActivate(), null, Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        registration?.Unregister(null);
        activate.Dispose();
        if (IsFirst)
        {
            mutex.ReleaseMutex();
        }

        mutex.Dispose();
    }
}

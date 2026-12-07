using System.Diagnostics;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Google;
using Diduny.Win.Core.Calendar.Microsoft;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;
using Diduny.Win.Native.Security;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Services;

/// <summary>
/// P7 A (spec 12 sections 1-2, 6.2): the calendar providers of this build, the connection with its 15-second tick and
/// the automatic recording linker. Create and use it on the UI thread; provider work runs on the thread pool and every
/// result comes back through <see cref="DispatcherQueue"/>. No business logic.
/// </summary>
public sealed class CalendarComposition : IDisposable
{
    private readonly DispatcherQueue dispatcher;
    private readonly CalendarRecordingLinker linker;
    private readonly RecordingsLibrary library;
    private readonly EventHandler libraryChanged;
    private CancellationTokenSource? connecting;
    private string meetingsStamp = string.Empty;
    private bool linkQueued;

    public CalendarComposition(DispatcherQueue dispatcher, AppPaths paths, SettingsStore settings, Localizer strings, RecordingsLibrary library, Func<nint> mainWindow)
    {
        this.dispatcher = dispatcher;
        this.library = library;
        Config = CalendarClientConfig.Value;
        var providers = new List<ICalendarProvider>();
        if (Config.MicrosoftConfigured)
        {
            var authorizer = new MsalCalendarAuthorizer(
                Config.MicrosoftClientId!, Path.Combine(paths.Root, "Calendar"), mainWindow, () => strings["Calendar_LoopbackSuccess"]);
            providers.Add(new GraphCalendarProvider(Config, new SocketsHttpHandler(), authorizer));
        }

        if (Config.GoogleConfigured)
        {
            providers.Add(new GoogleCalendarProvider(
                Config,
                new SocketsHttpHandler(),
                new CredentialSecretStore(AppInfo.Channel.HeaderValue()),
                OpenAuthorizeLinkAsync,
                () => strings["Calendar_LoopbackSuccess"]));
        }

        WebLinks = providers.OfType<ICalendarWebLinks>().ToList();
        Connection = new CalendarConnection(settings, providers);
        linker = new CalendarRecordingLinker(Connection, () => Connection.LinkerState, library);
        Connection.TickRequested += () => dispatcher.TryEnqueue(() => _ = Connection.TickAsync());
        Connection.Changed += OnConnectionChanged;
        libraryChanged = (_, _) => dispatcher.TryEnqueue(QueueLink);
        library.Changed += libraryChanged;
        Log.App.Info($"calendar providers microsoft={Config.MicrosoftConfigured} google={Config.GoogleConfigured} accounts={Connection.Configuration.Accounts.Count}");
    }

    public CalendarOAuthConfig Config { get; }

    public CalendarConnection Connection { get; }

    /// <summary>"Open in Calendar" links (Graph <c>webLink</c>, Google <c>htmlLink</c>), in memory only.</summary>
    public IReadOnlyList<ICalendarWebLinks> WebLinks { get; }

    /// <summary>The Google consent link while the browser sign-in waits, so the person can paste it elsewhere.</summary>
    public string? WaitingLink { get; private set; }

    /// <summary>True while a browser sign-in runs (the page shows the waiting row with Cancel).</summary>
    public bool IsConnecting => connecting is not null;

    /// <summary>Raised on the UI thread when <see cref="WaitingLink"/> or <see cref="IsConnecting"/> changes.</summary>
    public event Action? ConnectingChanged;

    public void Start()
    {
        if (!Config.AnyConfigured)
        {
            return;
        }

        Connection.Start();
        _ = Connection.RefreshAsync();
    }

    public async Task ConnectAsync(CalendarProvider provider)
    {
        if (connecting is not null)
        {
            return;
        }

        connecting = new CancellationTokenSource();
        ConnectingChanged?.Invoke();
        try
        {
            await Connection.ConnectAsync(provider, connecting.Token);
        }
        finally
        {
            connecting.Dispose();
            connecting = null;
            WaitingLink = null;
            ConnectingChanged?.Invoke();
        }
    }

    public void CancelConnect() => connecting?.Cancel();

    public string? WebLink(string meetingId) => WebLinks.Select(l => l.WebLink(meetingId)).FirstOrDefault(l => l is not null);

    public void Dispose()
    {
        library.Changed -= libraryChanged;
        Connection.Changed -= OnConnectionChanged;
        connecting?.Cancel();
        Connection.Stop();
    }

    private Task OpenAuthorizeLinkAsync(string url)
    {
        dispatcher.TryEnqueue(() =>
        {
            WaitingLink = url;
            ConnectingChanged?.Invoke();
        });
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // The waiting row shows the link to paste into a browser.
            Log.App.Info($"calendar browser did not open {Log.Error(ex)}");
        }

        return Task.CompletedTask;
    }

    private void OnConnectionChanged()
    {
        // A new set of events may match recordings that matched nothing before (Mac: EKEventStoreChanged).
        var stamp = string.Join("|", Connection.Meetings.Select(m => m.Id + "@" + m.LastModified?.ToUnixTimeSeconds()));
        if (Connection.FetchedAt is not null && stamp != meetingsStamp)
        {
            meetingsStamp = stamp;
            linker.CalendarChanged();
        }

        QueueLink();
    }

    private void QueueLink()
    {
        if (linkQueued)
        {
            return;
        }

        linkQueued = true;
        dispatcher.TryEnqueue(DispatcherQueuePriority.Low, async () =>
        {
            linkQueued = false;
            if (library.IsLoaded)
            {
                await linker.RunAsync();
            }
        });
    }
}

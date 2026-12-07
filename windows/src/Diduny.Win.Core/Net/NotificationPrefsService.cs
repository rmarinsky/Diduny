using System.Collections.Frozen;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Net;

// Port of: NotificationPrefsService.Kind (Diduny/Core/Services/NotificationPrefsService.swift). Display order.
public enum NotificationKind
{
    QuotaLow,
    QuotaExhausted,
    BillingFailed,
    SubscriptionEnding,
    News,
}

// Port of: NotificationPrefsService (Diduny/Core/Services/NotificationPrefsService.swift)
/// <summary>
/// Which messages the Diduny bot sends to the linked messenger (Telegram): GET and PUT /api/v1/notifications/prefs
/// (spec 07 section 12, spec 11 section 10.4). No client defaults: a kind the server leaves out shows off.
/// Windows deviation (spec 11 section 10.4): a failed change puts the switch back; the Mac keeps the new value.
/// </summary>
public sealed class NotificationPrefsService
{
    public const string Path = "/api/v1/notifications/prefs";

    public static readonly IReadOnlyList<NotificationKind> AllKinds = Enum.GetValues<NotificationKind>();

    private readonly Func<Func<HttpRequestMessage>, CancellationToken, Task<ProxyResponse>> send;
    private readonly Func<string, Uri> url;
    private readonly object gate = new();
    private FrozenDictionary<NotificationKind, bool>? prefs;
    private bool failed;

    public NotificationPrefsService(AuthService auth)
        : this((make, ct) => auth.PerformWithAuthAsync(make, cancellationToken: ct), path => auth.Transport.Url(path))
    {
        ArgumentNullException.ThrowIfNull(auth);
    }

    /// <param name="send">Sends a request with the session (the Mac transport closure, AuthService.performWithAuth).</param>
    /// <param name="url">Makes the proxy URL of a path (the Mac baseURL closure).</param>
    public NotificationPrefsService(Func<Func<HttpRequestMessage>, CancellationToken, Task<ProxyResponse>> send, Func<string, Uri> url)
    {
        this.send = send;
        this.url = url;
    }

    /// <summary>Raised after <see cref="Prefs"/> or <see cref="Failed"/> changed. Any thread.</summary>
    public event EventHandler? Changed;

    /// <summary>Null until read.</summary>
    public IReadOnlyDictionary<NotificationKind, bool>? Prefs
    {
        get
        {
            lock (gate)
            {
                return prefs;
            }
        }
    }

    /// <summary>The last read or change failed: "Couldn't update notifications. Try again."</summary>
    public bool Failed
    {
        get
        {
            lock (gate)
            {
                return failed;
            }
        }
    }

    /// <summary>The server's camelCase key of a kind.</summary>
    public static string Key(NotificationKind kind) => kind switch
    {
        NotificationKind.QuotaLow => "quotaLow",
        NotificationKind.QuotaExhausted => "quotaExhausted",
        NotificationKind.BillingFailed => "billingFailed",
        NotificationKind.SubscriptionEnding => "subscriptionEnding",
        NotificationKind.News => "news",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>The PUT body: only the kind that changed (<c>{"news": true}</c>).</summary>
    public static JsonObject Body(NotificationKind kind, bool enabled) => new() { [Key(kind)] = enabled };

    /// <summary>The value a switch shows: off for a kind the server left out, or before the first read.</summary>
    public bool IsOn(NotificationKind kind) => Prefs is { } values && values.TryGetValue(kind, out var on) && on;

    public Task RefreshAsync(CancellationToken cancellationToken = default) =>
        LoadAsync(() => new HttpRequestMessage(HttpMethod.Get, url(Path)), null, cancellationToken);

    /// <summary>Turns one kind on or off at once; the server answers with every preference.</summary>
    public Task SetAsync(NotificationKind kind, bool enabled, CancellationToken cancellationToken = default)
    {
        bool? previous = null;
        lock (gate)
        {
            if (prefs is { } current)
            {
                previous = current.TryGetValue(kind, out var was) && was;
                var next = current.ToDictionary();
                next[kind] = enabled;
                prefs = next.ToFrozenDictionary();
            }
        }

        OnChanged();
        return LoadAsync(
            () => new HttpRequestMessage(HttpMethod.Put, url(Path)) { Content = ProxyJson.Content(Body(kind, enabled)) },
            previous is { } old ? (kind, old) : null,
            cancellationToken);
    }

    /// <summary>Forgets the preferences (another account signed in, or signed out).</summary>
    public void Reset()
    {
        lock (gate)
        {
            prefs = null;
            failed = false;
        }

        OnChanged();
    }

    private async Task LoadAsync(Func<HttpRequestMessage> makeRequest, (NotificationKind Kind, bool Value)? revert, CancellationToken cancellationToken)
    {
        Dictionary<string, bool>? values = null;
        try
        {
            var response = await send(makeRequest, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccess)
            {
                values = ProxyJson.Decode<Dictionary<string, bool>>(response.Body);
            }
            else
            {
                Log.Network.Warning($"[Notifications] prefs call failed: HTTP {Log.Public(response.StatusCode)}");
            }
        }
        catch (Exception ex) when (ex is AuthException or HttpRequestException or TimeoutException or IOException
            or AppUpgradeRequiredException or OperationCanceledException)
        {
            Log.Network.Warning($"[Notifications] prefs call failed: {Log.Error(ex)}");
        }

        lock (gate)
        {
            if (values is not null)
            {
                prefs = AllKinds
                    .Where(kind => values.ContainsKey(Key(kind)))
                    .ToFrozenDictionary(kind => kind, kind => values[Key(kind)]);
                failed = false;
            }
            else
            {
                failed = true;
                if (revert is { } back && prefs is { } current)
                {
                    var next = current.ToDictionary();
                    next[back.Kind] = back.Value;
                    prefs = next.ToFrozenDictionary();
                }
            }
        }

        OnChanged();
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}

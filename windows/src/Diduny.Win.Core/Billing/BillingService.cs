using System.Text.Json.Nodes;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Billing;

/// <summary>Why the last billing call failed. The page shows a fixed, localized text for each (no server text).</summary>
public enum BillingFailure
{
    /// <summary>503 "Billing is not enabled": checkout is hidden until a reset.</summary>
    Unavailable,

    /// <summary>The payment link is not on the proxy host or not under /billing/checkout/.</summary>
    InvalidPaymentUrl,

    /// <summary>Another error answer.</summary>
    Failed,

    /// <summary>No network, timeout, or no session.</summary>
    Network,
}

/// <summary>The billing state the Account page shows (spec 07 section 9.2). Implemented by <see cref="BillingService"/>.</summary>
public interface IBillingService
{
    /// <summary>The signed-in account's plan; null before the first answer or after a reset.</summary>
    BillingState? State { get; }

    bool IsLoading { get; }

    BillingFailure? Failure { get; }

    /// <summary>Checkout was refused with "email_required" (an account made through Telegram).</summary>
    bool NeedsEmail { get; }

    bool CheckoutAvailable { get; }

    /// <summary>Raised after any property changed, on the thread of the call.</summary>
    event EventHandler? Changed;

    Task RefreshIfStaleAsync();

    Task RefreshAsync(bool sync = false);

    /// <summary>The checked payment URL to open in the browser, or null (see <see cref="Failure"/> and <see cref="NeedsEmail"/>).</summary>
    Task<Uri?> CheckoutAsync(BillingSelection selection);

    Task<bool> AbandonCheckoutAsync();

    /// <summary>Cancel (false) or resume (true) the renewal. Resume may answer with a payment URL.</summary>
    Task<Uri?> SetRenewalAsync(bool enabled);

    void Reset();
}

/// <summary>
/// Port of: BillingService (Diduny/Core/Services/BillingService.swift). One state per signed-in account; screens refetch
/// it at most once a minute (<see cref="Freshness"/>), explicit actions always. All calls are Bearer with a 20 s timeout.
/// </summary>
public sealed class BillingService(AuthService auth, ProxyTransport transport, Func<string> language, TimeProvider? clock = null) : IBillingService
{
    public static readonly TimeSpan Freshness = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private (string? Account, DateTimeOffset At)? fetched;
    private BillingState? storedState;
    private string? stateOwner;
    private int generation;
    private bool checkoutBlocked;

    public event EventHandler? Changed;

    /// <summary>Mac <c>publicPolicyURL</c>: the public terms, refunds and privacy page in the UI language.</summary>
    public static Uri PublicPolicyUrl(bool ukrainian) =>
        new($"https://rmarinsky.com.ua/{(ukrainian ? "legal" : "en/legal")}/#diduny-offer");

    /// <summary>The signed-in account's plan only: after a sign-out or account switch the previous one is never shown.</summary>
    public BillingState? State
    {
        get => stateOwner == auth.AccountId ? storedState : null;
        private set
        {
            storedState = value;
            stateOwner = auth.AccountId;
        }
    }

    public bool IsLoading { get; private set; }

    public BillingFailure? Failure { get; private set; }

    public bool NeedsEmail { get; private set; }

    public bool CheckoutAvailable => State?.CheckoutAvailable != false && !checkoutBlocked;

    public void Reset()
    {
        generation++;
        fetched = null;
        checkoutBlocked = false;
        IsLoading = false;
        State = null;
        Failure = null;
        NeedsEmail = false;
        Notify();
    }

    public async Task RefreshIfStaleAsync()
    {
        var current = auth.AccountId;
        if (fetched is { } last)
        {
            if (last.Account == current && time.GetUtcNow() - last.At < Freshness)
            {
                return;
            }

            if (last.Account != current)
            {
                Reset();
            }
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    public async Task RefreshAsync(bool sync = false)
    {
        if (IsLoading)
        {
            return;
        }

        var current = Begin();
        var requestedFor = auth.AccountId;
        try
        {
            var body = await RequestAsync(sync ? "sync" : "me", sync ? HttpMethod.Post : HttpMethod.Get).ConfigureAwait(true);
            var state = Decode<BillingState>(body);
            if (current != generation || auth.AccountId != requestedFor)
            {
                return;
            }

            State = state;
            fetched = (requestedFor, time.GetUtcNow());
            checkoutBlocked = false;
            Failure = null;
        }
        catch (BillingCallException ex) when (current == generation)
        {
            Record(ex.Failure);
        }
        finally
        {
            End(current);
        }
    }

    public async Task<Uri?> CheckoutAsync(BillingSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (IsLoading)
        {
            return null;
        }

        NeedsEmail = false;
        var current = Begin();
        try
        {
            var body = await RequestAsync("checkout", HttpMethod.Post, selection).ConfigureAwait(true);
            var url = ValidatedPaymentUrl(Decode<BillingCheckout>(body).PaymentUrl, transport.Url("/"));
            if (current != generation)
            {
                return null;
            }

            Failure = null;
            Log.Network.Info($"[Billing] checkout ready product={selection.Product} interval={selection.Interval} mode={selection.PaymentMode}");
            return url;
        }
        catch (BillingCallException ex) when (current == generation && ex.ServerError == "email_required")
        {
            // Not an error to show: the section asks for an email instead.
            NeedsEmail = true;
            Failure = null;
            return null;
        }
        catch (BillingCallException ex) when (current == generation)
        {
            Record(ex.Failure);
            return null;
        }
        finally
        {
            End(current);
        }
    }

    public async Task<bool> AbandonCheckoutAsync()
    {
        if (IsLoading)
        {
            return false;
        }

        var current = Begin();
        var requestedFor = auth.AccountId;
        try
        {
            var state = Decode<BillingState>(await RequestAsync("abandon", HttpMethod.Post).ConfigureAwait(true));
            if (current != generation || auth.AccountId != requestedFor)
            {
                return false;
            }

            State = state;
            Failure = null;
            return !state.HasPendingCheckout;
        }
        catch (BillingCallException ex) when (current == generation)
        {
            Record(ex.Failure);
            return false;
        }
        finally
        {
            End(current);
        }
    }

    public async Task<Uri?> SetRenewalAsync(bool enabled)
    {
        if (IsLoading)
        {
            return null;
        }

        var current = Begin();
        var requestedFor = auth.AccountId;
        try
        {
            var body = await RequestAsync(enabled ? "resume" : "cancel", HttpMethod.Post).ConfigureAwait(true);
            if (enabled && ProxyJson.Decode<BillingCheckout>(body) is { } checkout)
            {
                var url = ValidatedPaymentUrl(checkout.PaymentUrl, transport.Url("/"));
                if (current != generation)
                {
                    return null;
                }

                Failure = null;
                return url;
            }

            var state = Decode<BillingState>(body);
            if (current != generation || auth.AccountId != requestedFor)
            {
                return null;
            }

            State = state;
            checkoutBlocked = false;
            Failure = null;
        }
        catch (BillingCallException ex) when (current == generation)
        {
            Record(ex.Failure);
        }
        finally
        {
            End(current);
        }

        return null;
    }

    /// <summary>
    /// Spec 07 section 9.2: open a payment URL only on the base URL's scheme, host and port, with no user info, under
    /// /billing/checkout/. https only, except http on localhost.
    /// </summary>
    public static Uri ValidatedPaymentUrl(string value, Uri baseUrl)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url)
            || url.Host != baseUrl.Host || url.Port != baseUrl.Port || url.Scheme != baseUrl.Scheme
            || url.UserInfo.Length != 0
            || !(url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.Host is "localhost" or "127.0.0.1"))
            || !url.AbsolutePath.StartsWith("/billing/checkout/", StringComparison.Ordinal))
        {
            throw new BillingCallException(BillingFailure.InvalidPaymentUrl);
        }

        return url;
    }

    /// <summary>The checkout body (fixture billing.checkout.request.json): never a client price.</summary>
    public static JsonObject CheckoutBody(BillingSelection selection, string language)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var body = new JsonObject
        {
            ["billingInterval"] = selection.Interval == BillingInterval.Yearly ? "yearly" : "monthly",
            ["language"] = language,
        };
        if (selection.Product != BillingProduct.Pro)
        {
            body["product"] = selection.Product == BillingProduct.Support ? "support" : "cloud";
        }

        if (selection.PaymentMode == BillingPaymentMode.OneTime)
        {
            body["paymentMode"] = "one_time";
        }

        return body;
    }

    private int Begin()
    {
        IsLoading = true;
        Notify();
        return generation;
    }

    private void End(int current)
    {
        if (current == generation)
        {
            IsLoading = false;
        }

        Notify();
    }

    private void Record(BillingFailure failure)
    {
        if (failure == BillingFailure.Unavailable)
        {
            checkoutBlocked = true;
        }

        Failure = failure;
    }

    private void Notify() => Changed?.Invoke(this, EventArgs.Empty);

    private static T Decode<T>(byte[] body)
        where T : class =>
        ProxyJson.Decode<T>(body) ?? throw new BillingCallException(BillingFailure.Failed);

    private async Task<byte[]> RequestAsync(string path, HttpMethod method, BillingSelection? selection = null)
    {
        JsonNode? body = null;
        if (method == HttpMethod.Post)
        {
            body = selection is not null
                ? CheckoutBody(selection, language())
                : path == "resume" ? new JsonObject { ["language"] = language() } : new JsonObject();
        }

        ProxyResponse response;
        try
        {
            response = await auth.PerformWithAuthAsync(
                () => body is null
                    ? new HttpRequestMessage(method, transport.Url("/api/v1/billing/" + path))
                    : transport.JsonRequest(method, "/api/v1/billing/" + path, body.DeepClone()),
                Timeout).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is AuthException or HttpRequestException or TimeoutException or OperationCanceledException or AppUpgradeRequiredException)
        {
            Log.Network.Warning($"[Billing] {Log.Public(path)} failed {Log.Error(ex)}");
            throw new BillingCallException(BillingFailure.Network);
        }

        if (response.IsSuccess)
        {
            return response.Body;
        }

        var error = ProxyJson.Decode<BillingErrorResponse>(response.Body)?.Error;
        Log.Network.Warning($"[Billing] {Log.Public(path)} HTTP {Log.Public(response.StatusCode)}");
        if (response.StatusCode == 503 && error == "Billing is not enabled")
        {
            throw new BillingCallException(BillingFailure.Unavailable);
        }

        throw new BillingCallException(BillingFailure.Failed, error);
    }

    private sealed record BillingErrorResponse
    {
        public string? Error { get; init; }
    }
}

/// <summary>A failed billing call inside <see cref="BillingService"/>.</summary>
public sealed class BillingCallException : Exception
{
    public BillingCallException()
    {
    }

    public BillingCallException(string message)
        : base(message)
    {
    }

    public BillingCallException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public BillingCallException(BillingFailure failure, string? serverError = null)
    {
        Failure = failure;
        ServerError = serverError;
    }

    public BillingFailure Failure { get; }

    /// <summary>The <c>error</c> field of the answer; only compared with known codes, never shown or logged.</summary>
    public string? ServerError { get; }
}

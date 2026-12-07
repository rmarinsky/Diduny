using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Session;

public enum AuthState
{
    LoggedOut,
    OtpSent,
    LoggedIn,
}

// Port of: AuthError (Diduny/Core/Services/AuthService.swift). The UI maps the kind to its EN/UK text.
public enum AuthError
{
    InvalidEmail,
    InvalidOtp,
    InvalidUrl,
    InvalidResponse,
    NotAuthenticated,

    /// <summary>A non-2xx answer; <see cref="AuthException.StatusCode"/> holds the status ("Failed to send OTP (&lt;status&gt;)").</summary>
    ServerError,

    // P6 S5: adding an email (Mac AuthService.checkAddEmail) and the Telegram bot link.

    /// <summary>409 <c>email_taken</c>: "This email belongs to another Diduny account."</summary>
    EmailTaken,

    /// <summary>Any other 409: "This account already has an email."</summary>
    EmailAlreadySet,

    /// <summary>429 while adding an email: "Too many attempts. Try again in a few minutes."</summary>
    TooManyAttempts,

    /// <summary>422 on verify: "Wrong or expired code. Check the latest email, or resend the code." Not a session error.</summary>
    WrongOrExpiredCode,

    /// <summary>Any other add-email failure: "Couldn't add the email. Try again."</summary>
    AddEmailFailed,

    /// <summary>link-code failed or its URL is not https://t.me: "Couldn't connect Telegram. Try again."</summary>
    TelegramConnectFailed,

    /// <summary>DELETE /telegram/link failed: "Couldn't disconnect Telegram. Try again."</summary>
    TelegramDisconnectFailed,

    // Port of: GoogleSignInError (Diduny/Core/Services/GoogleSignIn.swift) and the Google messages of AuthService.

    /// <summary>GET /auth/google/config gave no client id: "Google sign-in isn't available now. Use an email code."</summary>
    GoogleUnavailable,

    /// <summary>The wait was cancelled (in the app or on the Google page): "Google sign-in was cancelled." The UI shows nothing.</summary>
    GoogleCancelled,

    /// <summary>The listener or the exchange failed: "Google sign-in didn't finish. Try again."</summary>
    GoogleFailed,

    /// <summary>POST /auth/google answered 403: "Google can't confirm this address. Use an email code."</summary>
    GoogleCannotConfirm,

    /// <summary>POST /auth/google/link answered 409: "This Google account is used by another Diduny account."</summary>
    GoogleAccountTaken,

    /// <summary>DELETE /auth/google/link failed: "Couldn't unlink Google. Try again."</summary>
    GoogleUnlinkFailed,

    // Port of: MessengerSignInError (Diduny/Core/Services/AuthService.swift) and the messenger messages of AuthService.

    /// <summary>messenger/start answered 404 (no bot): "Telegram sign-in isn't available right now. Use Google or an email code."</summary>
    TelegramSignInUnavailable,

    /// <summary>messenger/start failed otherwise, or its URL is not https://t.me: "Couldn't open Telegram. Try again."</summary>
    TelegramOpenFailed,

    /// <summary>messenger/verify 401 <c>wrong_code</c>: "Wrong code. Check the latest message from the Diduny bot."</summary>
    MessengerWrongCode,

    /// <summary>messenger/verify 401 <c>not_started</c>: "Press Start in the Diduny bot first. It then sends the code."</summary>
    MessengerNotStarted,

    /// <summary>messenger/verify 401 with another reason (expired, used, locked): "This sign-in has expired. Start again."</summary>
    MessengerExpired,

    /// <summary>messenger/verify answered neither 2xx, 401 nor 429 (an outage keeps the sign-in going): "Couldn't check the code. Try again."</summary>
    CodeCheckFailed,
}

public sealed class AuthException : Exception
{
    public AuthException()
        : this(AuthError.InvalidResponse)
    {
    }

    public AuthException(string message)
        : base(message)
    {
    }

    public AuthException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public AuthException(AuthError error, int? statusCode = null)
        : base(statusCode is { } status ? $"{error} ({status})" : error.ToString())
    {
        Error = error;
        StatusCode = statusCode;
    }

    public AuthError Error { get; }

    public int? StatusCode { get; }
}

// Port of: AuthService.GoogleAccount (Diduny/Core/Services/AuthService.swift). Stored as JSON under
// SecretKeys.GoogleAccount with the Mac Codable keys.
public sealed record GoogleAccount(
    [property: JsonPropertyName("email")] string Email,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("pictureURL")] string? PictureUrl);

// Port of: TokenResponse (Diduny/Core/Services/AuthService.swift). Spec 07 section 4.2.
public sealed record TokenResponse
{
    public required string AccessToken { get; init; }

    /// <summary>Unix time in milliseconds.</summary>
    public required long AccessTokenExpiresAt { get; init; }

    public required string RefreshToken { get; init; }

    public AuthUser? User { get; init; }
}

// Port of: AuthUser (Diduny/Core/Services/AuthService.swift). Each field can be missing or null.
public sealed record AuthUser
{
    public string? Id { get; init; }

    /// <summary>Null for an account made through a messenger until it adds one.</summary>
    public string? Email { get; init; }

    public string? Name { get; init; }

    public string? PictureUrl { get; init; }

    public string? GoogleEmail { get; init; }
}

// Port of: UserResponse (Diduny/Core/Services/AuthService.swift). GET /auth/me.
public sealed record UserResponse
{
    public required AuthUser User { get; init; }
}

// Port of: AuthService.TelegramLink (Diduny/Core/Services/AuthService.swift). GET /api/v1/telegram/link (spec 07
// section 10). The username is private: never log it.
public sealed record TelegramLink(bool Linked, string? Username = null);

// Port of: AuthService.MessengerSignIn (Diduny/Core/Services/AuthService.swift). POST /auth/messenger/start (spec 07
// section 4.5): open Url (the bot), then send the code it posts with LoginId. The URL is private: never log it.
public sealed record MessengerSignIn(string LoginId, Uri Url, long ExpiresAt);

// Port of: AuthService (Diduny/Core/Services/AuthService.swift): session, email code, Google sign-in and link/unlink
// (signInWithGoogle, linkGoogle, unlinkGoogle, googleGrant), messenger sign-in (messengerSignInStart,
// messengerSignInVerify), refresh, logout, me, adding an email (addEmailSend, addEmailVerify) and the Telegram bot link
// (refreshTelegramLink, telegramConnectURL, unlinkTelegram).
// TODO: AnalyticsService.reset on sign-out and moveAnalyticsWithdrawals arrive with the analytics port.
/// <summary>
/// The signed-in session. Tokens live in <see cref="ISecretStore"/> (spec 08 section 10). Never log a token or an email.
/// Calls that need a session go through <see cref="PerformWithAuthAsync"/>: one refresh and one retry after a 401.
/// </summary>
public sealed class AuthService
{
    /// <summary>The client refreshes before a call when the access token expires in less than this (spec 07 section 3).</summary>
    public const long PreRefreshMilliseconds = 60_000;

    public static readonly TimeSpan LogoutTimeout = TimeSpan.FromSeconds(10);

    /// <summary>GET /auth/me runs at most once a minute.</summary>
    public static readonly TimeSpan AccountRefreshInterval = TimeSpan.FromSeconds(60);

    private readonly ProxyTransport transport;
    private readonly ISecretStore store;
    private readonly TimeProvider time;
    private readonly object gate = new();
    private Task? refreshTask;
    private CancellationTokenSource? refreshCancel;
    private int otpFlowGeneration;
    private DateTimeOffset? accountRefreshedAt;
    private readonly Func<string, IGoogleAuthorization>? makeGoogleSession;
    private IGoogleAuthorization? googleSession;

    /// <param name="transport">The proxy client.</param>
    /// <param name="store">The secure token store.</param>
    /// <param name="time">The clock.</param>
    /// <param name="makeGoogleSession">
    /// Starts one Google authorization for a client id (the app passes <see cref="GoogleAuthorizationSession.Start"/> with
    /// the system browser). Null: Google sign-in is not available (tests never open a browser).
    /// </param>
    public AuthService(ProxyTransport transport, ISecretStore store, TimeProvider? time = null, Func<string, IGoogleAuthorization>? makeGoogleSession = null)
    {
        this.transport = transport;
        this.store = store;
        this.time = time ?? TimeProvider.System;
        this.makeGoogleSession = makeGoogleSession;

        var hasCompleteSession = SecretKeys.HasCompleteSession(store)
            && long.TryParse(store.Read(SecretKeys.AccessTokenExpiresAt), out _);
        State = hasCompleteSession ? AuthState.LoggedIn : AuthState.LoggedOut;

        // OPEN-QUESTION: the Mac keeps an unreadable session ("Deny" on the Keychain prompt); ISecretStore has no
        // refused-read state, so a partial session is always cleared here.
        if (!hasCompleteSession)
        {
            SecretKeys.DeleteAll(store);
        }

        UserEmail = store.Read(SecretKeys.UserEmail);
        UserId = store.Read(SecretKeys.UserId);
        GoogleAccount = ReadGoogleAccount(store.Read(SecretKeys.GoogleAccount));
    }

    /// <summary>Raised after a sign-in, a sign-out or an account change. It can run on any thread.</summary>
    public event EventHandler? Changed;

    public AuthState State { get; private set; }

    public bool IsLoggedIn => State == AuthState.LoggedIn;

    public string? PendingOtpEmail { get; private set; }

    /// <summary>Nil for an account made through a messenger until it adds an email.</summary>
    public string? UserEmail { get; private set; }

    public string? UserId { get; private set; }

    /// <summary>Identifies the signed-in account for caches: the id, else the email.</summary>
    public string? AccountId => UserId ?? UserEmail;

    public GoogleAccount? GoogleAccount { get; private set; }

    /// <summary>Google is open in a browser and the app waits for the redirect.</summary>
    public bool IsWaitingForGoogle { get; private set; }

    /// <summary>While waiting: the link of the Google page, to paste into any browser. Never log it.</summary>
    public Uri? GoogleAuthorizationUrl => Volatile.Read(ref googleSession)?.AuthorizationUrl;

    /// <summary>Null until read, or while the server has no Telegram bot (404).</summary>
    public TelegramLink? TelegramLink { get; private set; }

    /// <summary>The transport this session authenticates (other account services build their requests on it).</summary>
    public ProxyTransport Transport => transport;

    public static bool IsValidEmail(string email)
    {
        ArgumentNullException.ThrowIfNull(email);
        if (email.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var parts = email.Split('@');
        if (parts.Length != 2 || parts[0].Length == 0)
        {
            return false;
        }

        var domain = parts[1].Split('.');
        return domain.Length >= 2 && domain.All(p => p.Length > 0);
    }

    /// <summary>Six ASCII digits.</summary>
    public static bool IsValidOtp(string code) => code is { Length: 6 } && code.All(char.IsAsciiDigit);

    public async Task SendOtpAsync(string email, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(email);
        email = email.Trim();
        if (!IsValidEmail(email))
        {
            throw new AuthException(AuthError.InvalidEmail);
        }

        var generation = Volatile.Read(ref otpFlowGeneration);
        await PerformAsync(transport.JsonRequest(HttpMethod.Post, "/api/v1/auth/send-otp", SendOtpBody(email)), cancellationToken)
            .ConfigureAwait(false);
        if (generation != Volatile.Read(ref otpFlowGeneration))
        {
            return;
        }

        PendingOtpEmail = email;
        State = AuthState.OtpSent;
        OnChanged();
    }

    public Task ResendOtpAsync(CancellationToken cancellationToken = default) =>
        PendingOtpEmail is { } email
            ? SendOtpAsync(email, cancellationToken)
            : throw new AuthException(AuthError.NotAuthenticated);

    public async Task VerifyOtpAsync(string email, string code, CancellationToken cancellationToken = default)
    {
        if (!IsValidOtp(code))
        {
            throw new AuthException(AuthError.InvalidOtp);
        }

        var generation = Volatile.Read(ref otpFlowGeneration);
        var body = await PerformAsync(
            transport.JsonRequest(HttpMethod.Post, "/api/v1/auth/verify-otp", VerifyOtpBody(email, code)),
            cancellationToken).ConfigureAwait(false);
        if (generation != Volatile.Read(ref otpFlowGeneration))
        {
            return;
        }

        CompleteSignIn(body, email);
    }

    public void CancelOtpFlow()
    {
        Interlocked.Increment(ref otpFlowGeneration);
        PendingOtpEmail = null;
        State = AuthState.LoggedOut;
        OnChanged();
    }

    /// <summary>Clears the tokens first, then revokes the session on the server (10 s, answer ignored).</summary>
    public async Task LogoutAsync()
    {
        Task? inFlight;
        lock (gate)
        {
            inFlight = refreshTask;
            refreshCancel?.Cancel();
        }

        if (inFlight is not null)
        {
            try
            {
                await inFlight.ConfigureAwait(false);
            }
            catch (Exception ex) when (IsExpectedFailure(ex))
            {
            }
        }

        var accessToken = store.Read(SecretKeys.AccessToken);
        ClearTokens();

        var request = new HttpRequestMessage(HttpMethod.Post, transport.Url("/api/v1/auth/logout"));
        ProxyTransport.SetBearer(request, accessToken);
        try
        {
            await transport.SendAsync(request, LogoutTimeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
        }
    }

    /// <summary>The access token, refreshed first when it expires in under 60 s. Null when signed out or the refresh failed.</summary>
    public async Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        var accessToken = store.Read(SecretKeys.AccessToken);
        if (accessToken is null)
        {
            return null;
        }

        var nowMilliseconds = time.GetUtcNow().ToUnixTimeMilliseconds();
        if (!long.TryParse(store.Read(SecretKeys.AccessTokenExpiresAt), out var expiresAt)
            || expiresAt - nowMilliseconds <= PreRefreshMilliseconds)
        {
            try
            {
                await RefreshTokensAsync(cancellationToken).ConfigureAwait(false);
                return store.Read(SecretKeys.AccessToken);
            }
            catch (Exception ex) when (IsExpectedFailure(ex) && !cancellationToken.IsCancellationRequested)
            {
                Log.Network.Error($"[Auth] Token refresh failed: {Log.Error(ex)}");
                return null;
            }
        }

        return accessToken;
    }

    /// <summary>
    /// Sends the request from <paramref name="makeRequest"/> with the bearer token. After a 401 it refreshes the session
    /// once and sends a new request once. A second 401 signs the user out (spec 07 section 3) and returns that answer.
    /// </summary>
    public async Task<ProxyResponse> PerformWithAuthAsync(
        Func<HttpRequestMessage> makeRequest,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(makeRequest);
        var first = await SendAuthenticatedAsync(makeRequest(), timeout, cancellationToken).ConfigureAwait(false);
        if (first.StatusCode != 401)
        {
            return first;
        }

        await RefreshTokensAsync(cancellationToken).ConfigureAwait(false);
        var retry = await SendAuthenticatedAsync(makeRequest(), timeout, cancellationToken).ConfigureAwait(false);
        if (retry.StatusCode == 401)
        {
            // Deviation from the Mac code, which returns the second 401 without a sign-out; spec 07 section 3 asks for it.
            Log.Network.Warning($"[Auth] 401 after a refresh: signing out");
            ClearTokens();
        }

        return retry;
    }

    // Port of: AsyncTranscriptionJobService.openEventStream (Diduny/Core/Services/AsyncTranscriptionJobService.swift)
    /// <summary>
    /// P9 jobs: the streaming variant of <see cref="PerformWithAuthAsync"/>. Returns once the headers arrive, with the
    /// body unread (an event stream); the caller disposes the answer. After a 401 it refreshes once and opens once more
    /// (as the Mac, no sign-out here: the next plain call signs out on a second 401).
    /// </summary>
    public async Task<HttpResponseMessage> OpenStreamWithAuthAsync(Func<HttpRequestMessage> makeRequest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(makeRequest);
        var first = await OpenAuthenticatedStreamAsync(makeRequest(), cancellationToken).ConfigureAwait(false);
        if ((int)first.StatusCode != 401)
        {
            return first;
        }

        first.Dispose();
        Log.Network.Info($"[Auth] stream 401: refreshing and opening again");
        await RefreshTokensAsync(cancellationToken).ConfigureAwait(false);
        return await OpenAuthenticatedStreamAsync(makeRequest(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Adds the bearer token (refreshed first when near expiry) to <paramref name="request"/>.</summary>
    public async Task AuthenticateAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ProxyTransport.SetBearer(request, await GetAccessTokenAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>One refresh at a time: other callers wait for the one in flight.</summary>
    public Task RefreshTokensAsync(CancellationToken cancellationToken = default)
    {
        Task task;
        lock (gate)
        {
            if (refreshTask is null)
            {
                refreshCancel = new CancellationTokenSource();
                refreshTask = RunRefreshAsync(refreshCancel.Token);
            }

            task = refreshTask;
        }

        return task.WaitAsync(cancellationToken);
    }

    /// <summary>Reads the account from the server (another device may have linked Google or added the email); at most once a minute.</summary>
    public async Task RefreshAccountAsync(CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        if (!IsLoggedIn || (accountRefreshedAt is { } last && now - last <= AccountRefreshInterval))
        {
            return;
        }

        accountRefreshedAt = now;
        ProxyResponse response;
        try
        {
            response = await PerformWithAuthAsync(
                () => new HttpRequestMessage(HttpMethod.Get, transport.Url("/api/v1/auth/me")),
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsExpectedFailure(ex) && !cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (response.StatusCode != 200 || ProxyJson.Decode<UserResponse>(response.Body)?.User is not { } user)
        {
            return;
        }

        SetGoogleAccount(user);
        if (user.Id is { } id && id != UserId && TrySave(SecretKeys.UserId, id))
        {
            UserId = id;
        }

        if (user.Email is { } email && email != UserEmail && TrySave(SecretKeys.UserEmail, email))
        {
            UserEmail = email;
        }

        OnChanged();
    }

    // Port of: AuthService.messengerSignInStart (Diduny/Core/Services/AuthService.swift)

    /// <summary>
    /// POST /api/v1/auth/messenger/start <c>{"channel"}</c>: starts sign-in through a messenger bot ("telegram"). Only an
    /// https URL with host t.me is returned. 429 is TooManyAttempts, 404 (no bot) TelegramSignInUnavailable, anything
    /// else TelegramOpenFailed.
    /// </summary>
    public async Task<MessengerSignIn> StartMessengerSignInAsync(string channel, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(channel);
        var response = await transport.SendAsync(
            transport.JsonRequest(HttpMethod.Post, "/api/v1/auth/messenger/start", new JsonObject { ["channel"] = channel }),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (response.IsSuccess && ProxyJson.Decode<MessengerStartBody>(response.Body) is { } start
            && IsTelegramUrl(start.Url, out var url))
        {
            return new MessengerSignIn(start.LoginId, url, start.ExpiresAt);
        }

        var kind = response.StatusCode switch
        {
            429 => AuthError.TooManyAttempts,

            // The server has no bot: trying again will not help.
            404 => AuthError.TelegramSignInUnavailable,
            _ => AuthError.TelegramOpenFailed,
        };
        Log.Network.Warning($"[Auth] Messenger sign-in start refused: HTTP {Log.Public(response.StatusCode)} kind={kind}");
        throw new AuthException(kind, response.StatusCode);
    }

    // Port of: AuthService.messengerSignInVerify (Diduny/Core/Services/AuthService.swift)

    /// <summary>
    /// POST /api/v1/auth/messenger/verify <c>{"loginId","code"}</c>: exchanges the code the bot sent for a session (an
    /// account without email on first sign-in). Only a 401 is about the code (its <c>reason</c>); an outage keeps the
    /// sign-in going (CodeCheckFailed).
    /// </summary>
    public async Task VerifyMessengerSignInAsync(string loginId, string code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(loginId);
        if (!IsValidOtp(code))
        {
            throw new AuthException(AuthError.InvalidOtp);
        }

        var response = await transport.SendAsync(
            transport.JsonRequest(HttpMethod.Post, "/api/v1/auth/messenger/verify", new JsonObject { ["loginId"] = loginId, ["code"] = code }),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            var kind = response.StatusCode switch
            {
                429 => AuthError.TooManyAttempts,
                401 => ProxyJson.Decode<MessengerFailure>(response.Body)?.Reason switch
                {
                    "wrong_code" => AuthError.MessengerWrongCode,
                    "not_started" => AuthError.MessengerNotStarted,
                    _ => AuthError.MessengerExpired,
                },
                _ => AuthError.CodeCheckFailed,
            };
            Log.Network.Warning($"[Auth] Messenger sign-in verify refused: HTTP {Log.Public(response.StatusCode)} kind={kind}");
            throw new AuthException(kind, response.StatusCode);
        }

        CompleteSignIn(response.Body, email: null);
    }

    // Port of: AuthService.googleGrant (Diduny/Core/Services/AuthService.swift), its config call

    /// <summary>
    /// GET /api/v1/auth/google/config: the Google client id, or null when the server answers anything else (Google
    /// sign-in is off). Network failures throw.
    /// </summary>
    public async Task<string?> GetGoogleClientIdAsync(CancellationToken cancellationToken = default)
    {
        var response = await transport.SendAsync(
            new HttpRequestMessage(HttpMethod.Get, transport.Url("/api/v1/auth/google/config")),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return response.StatusCode == 200 && ProxyJson.Decode<GoogleClient>(response.Body)?.ClientId is { Length: > 0 } clientId
            ? clientId
            : null;
    }

    /// <summary>Whether the Google rows show: the config answered with a client id and this app can open a browser.</summary>
    public async Task<bool> IsGoogleAvailableAsync(CancellationToken cancellationToken = default)
    {
        if (makeGoogleSession is null)
        {
            return false;
        }

        try
        {
            return await GetGoogleClientIdAsync(cancellationToken).ConfigureAwait(false) is not null;
        }
        catch (Exception ex) when (IsExpectedFailure(ex) && !cancellationToken.IsCancellationRequested)
        {
            Log.Network.Warning($"[Auth] Google config failed: {Log.Error(ex)}");
            return false;
        }
    }

    // Port of: AuthService.signInWithGoogle (Diduny/Core/Services/AuthService.swift)

    /// <summary>
    /// Opens Google in the browser, waits for the redirect to this PC, then POST /api/v1/auth/google
    /// <c>{"code","codeVerifier","redirectUri"}</c>. 403 is GoogleCannotConfirm (offer the email code).
    /// </summary>
    public async Task SignInWithGoogleAsync(CancellationToken cancellationToken = default)
    {
        var grant = await GoogleGrantAsync(cancellationToken).ConfigureAwait(false);
        var response = await transport.SendAsync(
            transport.JsonRequest(HttpMethod.Post, "/api/v1/auth/google", GoogleBody(grant)),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        switch (response.StatusCode)
        {
            case >= 200 and <= 299:
                CompleteSignIn(response.Body, email: null);
                break;
            case 403:
                throw new AuthException(AuthError.GoogleCannotConfirm, 403);
            default:
                Log.Network.Error($"[Auth] Google sign-in: server answered {Log.Public(response.StatusCode)}");
                throw new AuthException(AuthError.GoogleFailed, response.StatusCode);
        }
    }

    // Port of: AuthService.linkGoogle (Diduny/Core/Services/AuthService.swift)

    /// <summary>
    /// Adds a Google account to the signed-in user (its email may differ from the account email): POST
    /// /api/v1/auth/google/link (Bearer) → <c>{"user"}</c>. 409 is GoogleAccountTaken.
    /// </summary>
    public async Task LinkGoogleAsync(CancellationToken cancellationToken = default)
    {
        var grant = await GoogleGrantAsync(cancellationToken).ConfigureAwait(false);
        var response = await PerformWithAuthAsync(
            () => transport.JsonRequest(HttpMethod.Post, "/api/v1/auth/google/link", GoogleBody(grant)),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        switch (response.StatusCode)
        {
            case >= 200 and <= 299:
                var user = ProxyJson.Decode<UserResponse>(response.Body)?.User ?? throw new AuthException(AuthError.InvalidResponse);
                SetGoogleAccount(user);
                OnChanged();
                break;
            case 409:
                throw new AuthException(AuthError.GoogleAccountTaken, 409);
            default:
                Log.Network.Error($"[Auth] Google link: server answered {Log.Public(response.StatusCode)}");
                throw new AuthException(AuthError.GoogleFailed, response.StatusCode);
        }
    }

    // Port of: AuthService.unlinkGoogle (Diduny/Core/Services/AuthService.swift)

    /// <summary>DELETE /api/v1/auth/google/link (Bearer). Any non-2xx is GoogleUnlinkFailed.</summary>
    public async Task UnlinkGoogleAsync(CancellationToken cancellationToken = default)
    {
        var response = await PerformWithAuthAsync(
            () => transport.JsonRequest(HttpMethod.Delete, "/api/v1/auth/google/link", new JsonObject()),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            Log.Network.Warning($"[Auth] Google unlink failed: HTTP {Log.Public(response.StatusCode)}");
            throw new AuthException(AuthError.GoogleUnlinkFailed, response.StatusCode);
        }

        SetGoogleAccount((GoogleAccount?)null);
        OnChanged();
    }

    // Port of: AuthService.reopenGoogle (Diduny/Core/Services/AuthService.swift). Windows has no browser menu: the
    // default browser opens the same page again.

    /// <summary>While waiting: opens the same Google page again.</summary>
    public void ReopenGoogle() => Volatile.Read(ref googleSession)?.Open();

    // Port of: AuthService.cancelGoogle (Diduny/Core/Services/AuthService.swift)
    public void CancelGoogle() => Volatile.Read(ref googleSession)?.Cancel();

    internal static JsonObject GoogleBody(GoogleGrant grant) => new()
    {
        ["code"] = grant.Code,
        ["codeVerifier"] = grant.CodeVerifier,
        ["redirectUri"] = grant.RedirectUri,
    };

    // Port of: AuthService.addEmailSend (Diduny/Core/Services/AuthService.swift)

    /// <summary>
    /// POST /api/v1/auth/email/link/send (Bearer): sends a code to add an email to an account made through a messenger.
    /// The address is trimmed and lower-cased. Throws <see cref="AuthException"/> with an add-email kind.
    /// </summary>
    public async Task SendEmailLinkCodeAsync(string email, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(email);
        var address = NormalizeLinkEmail(email);
        if (!IsValidEmail(address))
        {
            throw new AuthException(AuthError.InvalidEmail);
        }

        var response = await PerformWithAuthAsync(
            () => transport.JsonRequest(HttpMethod.Post, "/api/v1/auth/email/link/send", SendOtpBody(address)),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await RefreshIfEmailAddedElsewhereAsync(response, cancellationToken).ConfigureAwait(false);
        CheckAddEmail(response, verifying: false);
    }

    // Port of: AuthService.addEmailVerify (Diduny/Core/Services/AuthService.swift)

    /// <summary>
    /// POST /api/v1/auth/email/link/verify (Bearer): adds the email with the code sent to it; <see cref="UserEmail"/> is
    /// the answer's <c>user.email</c>, else the typed address. A 422 is a wrong code, never a session error.
    /// </summary>
    public async Task VerifyEmailLinkAsync(string email, string code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(email);
        if (!IsValidOtp(code))
        {
            throw new AuthException(AuthError.InvalidOtp);
        }

        var address = NormalizeLinkEmail(email);
        var response = await PerformWithAuthAsync(
            () => transport.JsonRequest(HttpMethod.Post, "/api/v1/auth/email/link/verify", VerifyOtpBody(address, code)),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await RefreshIfEmailAddedElsewhereAsync(response, cancellationToken).ConfigureAwait(false);
        CheckAddEmail(response, verifying: true);
        var added = ProxyJson.Decode<UserResponse>(response.Body)?.User.Email ?? address;
        store.Write(SecretKeys.UserEmail, added);
        UserEmail = added;
        OnChanged();
    }

    // Port of: AuthService.refreshTelegramLink (Diduny/Core/Services/AuthService.swift)

    /// <summary>GET /api/v1/telegram/link. A server without the bot (404) leaves <see cref="TelegramLink"/> null; other failures keep it.</summary>
    public async Task RefreshTelegramLinkAsync(CancellationToken cancellationToken = default)
    {
        if (!IsLoggedIn)
        {
            return;
        }

        ProxyResponse response;
        try
        {
            response = await PerformWithAuthAsync(
                () => new HttpRequestMessage(HttpMethod.Get, transport.Url("/api/v1/telegram/link")),
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsExpectedFailure(ex) && !cancellationToken.IsCancellationRequested)
        {
            Log.Network.Warning($"[Auth] Telegram link read failed: {Log.Error(ex)}");
            return;
        }

        if (response.StatusCode == 404 && TelegramLink is not null)
        {
            TelegramLink = null;
            OnChanged();
        }

        // Signed out while the request ran: keep the cleared state.
        if (response.StatusCode != 200 || ProxyJson.Decode<TelegramLink>(response.Body) is not { } link || !IsLoggedIn)
        {
            return;
        }

        if (link != TelegramLink)
        {
            TelegramLink = link;
            OnChanged();
        }
    }

    // Port of: AuthService.telegramConnectURL (Diduny/Core/Services/AuthService.swift)

    /// <summary>
    /// POST /api/v1/telegram/link-code: a one-time t.me link; pressing Start in the bot links that Telegram account.
    /// Only an https URL with host t.me is returned. Never log it.
    /// </summary>
    public async Task<Uri> CreateTelegramLinkCodeAsync(CancellationToken cancellationToken = default)
    {
        var response = await PerformWithAuthAsync(
            () => transport.JsonRequest(HttpMethod.Post, "/api/v1/telegram/link-code", new JsonObject()),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess || ProxyJson.Decode<TelegramLinkCode>(response.Body)?.Url is not { } text
            || !IsTelegramUrl(text, out var url))
        {
            Log.Network.Warning($"[Auth] Telegram link code refused: HTTP {Log.Public(response.StatusCode)}");
            throw new AuthException(AuthError.TelegramConnectFailed, response.StatusCode);
        }

        return url;
    }

    // Port of: AuthService.unlinkTelegram (Diduny/Core/Services/AuthService.swift)

    /// <summary>DELETE /api/v1/telegram/link; the state comes from the answer, or not linked when it is unreadable.</summary>
    public async Task UnlinkTelegramAsync(CancellationToken cancellationToken = default)
    {
        var response = await PerformWithAuthAsync(
            () => transport.JsonRequest(HttpMethod.Delete, "/api/v1/telegram/link", new JsonObject()),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            Log.Network.Warning($"[Auth] Telegram unlink failed: HTTP {Log.Public(response.StatusCode)}");
            throw new AuthException(AuthError.TelegramDisconnectFailed, response.StatusCode);
        }

        TelegramLink = ProxyJson.Decode<TelegramLink>(response.Body) ?? new TelegramLink(false);
        OnChanged();
    }

    /// <summary>An https URL whose host is t.me (case-insensitive).</summary>
    public static bool IsTelegramUrl(string text, out Uri url)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Uri.TryCreate(text, UriKind.Absolute, out var parsed)
            && parsed.Scheme == Uri.UriSchemeHttps
            && string.Equals(parsed.Host, "t.me", StringComparison.OrdinalIgnoreCase))
        {
            url = parsed;
            return true;
        }

        url = null!;
        return false;
    }

    internal static string NormalizeLinkEmail(string email) => email.Trim().ToLowerInvariant();

    internal static JsonObject SendOtpBody(string email) => new() { ["email"] = email };

    internal static JsonObject VerifyOtpBody(string email, string otp) => new() { ["email"] = email, ["otp"] = otp };

    internal static JsonObject RefreshBody(string refreshToken) => new() { ["refreshToken"] = refreshToken };

    // Port of: AuthService.checkAddEmail (Diduny/Core/Services/AuthService.swift)
    private static void CheckAddEmail(ProxyResponse response, bool verifying)
    {
        if (response.IsSuccess)
        {
            return;
        }

        var error = ProxyJson.Decode<ErrorBody>(response.Body)?.Error;
        var kind = (response.StatusCode, error) switch
        {
            (409, "email_taken") => AuthError.EmailTaken,
            (409, _) => AuthError.EmailAlreadySet,
            (429, _) => AuthError.TooManyAttempts,

            // 422: a wrong or expired code (the server avoids 401, which means "session").
            (422, _) when verifying => AuthError.WrongOrExpiredCode,
            (400, _) when !verifying => AuthError.InvalidEmail,
            _ => AuthError.AddEmailFailed,
        };
        Log.Network.Warning($"[Auth] Add email refused: HTTP {Log.Public(response.StatusCode)} kind={kind}");
        throw new AuthException(kind, response.StatusCode);
    }

    private static bool IsExpectedFailure(Exception ex) => ex is AuthException or HttpRequestException or TimeoutException
        or OperationCanceledException or AppUpgradeRequiredException or IOException or JsonException;

    private static GoogleAccount? ReadGoogleAccount(string? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<GoogleAccount>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Port of: AuthService.googleGrant (Diduny/Core/Services/AuthService.swift)
    private async Task<GoogleGrant> GoogleGrantAsync(CancellationToken cancellationToken)
    {
        CancelGoogle();
        if (makeGoogleSession is null
            || await GetGoogleClientIdAsync(cancellationToken).ConfigureAwait(false) is not { } clientId)
        {
            throw new AuthException(AuthError.GoogleUnavailable);
        }

        var google = makeGoogleSession(clientId);
        Volatile.Write(ref googleSession, google);
        IsWaitingForGoogle = true;
        OnChanged();
        try
        {
            using var registration = cancellationToken.Register(google.Cancel);
            google.Open();
            return await google.GrantAsync().ConfigureAwait(false);
        }
        finally
        {
            if (Interlocked.CompareExchange(ref googleSession, null, google) == google)
            {
                IsWaitingForGoogle = false;
                OnChanged();
            }

            (google as IDisposable)?.Dispose();
        }
    }

    /// <summary>The account got an email elsewhere (another PC): read it, so the Add an email row goes away.</summary>
    private async Task RefreshIfEmailAddedElsewhereAsync(ProxyResponse response, CancellationToken cancellationToken)
    {
        if (response.StatusCode != 409
            || !System.Text.Encoding.UTF8.GetString(response.Body).Contains("email_already_set", StringComparison.Ordinal))
        {
            return;
        }

        accountRefreshedAt = null;
        await RefreshAccountAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RunRefreshAsync(CancellationToken cancellationToken)
    {
        // Leave the lock in RefreshTokensAsync before any work, so the task is stored before it can finish.
        await Task.Yield();
        try
        {
            await PerformTokenRefreshAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (gate)
            {
                refreshTask = null;
                refreshCancel?.Dispose();
                refreshCancel = null;
            }
        }
    }

    private async Task PerformTokenRefreshAsync(CancellationToken cancellationToken)
    {
        var refreshToken = store.Read(SecretKeys.RefreshToken) ?? throw new AuthException(AuthError.NotAuthenticated);
        try
        {
            var body = await PerformAsync(
                transport.JsonRequest(HttpMethod.Post, "/api/v1/auth/refresh", RefreshBody(refreshToken)),
                cancellationToken).ConfigureAwait(false);
            if (ProxyJson.Decode<TokenResponse>(body) is not { } response)
            {
                ClearTokens();
                throw new AuthException(AuthError.InvalidResponse);
            }

            Store(response, UserEmail);
            State = AuthState.LoggedIn;
            OnChanged();
        }
        catch (AuthException ex) when (ex.Error == AuthError.NotAuthenticated)
        {
            ClearTokens();
            throw;
        }
    }

    private async Task<ProxyResponse> SendAuthenticatedAsync(HttpRequestMessage request, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        await AuthenticateAsync(request, cancellationToken).ConfigureAwait(false);
        return await transport.SendAsync(request, timeout, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> OpenAuthenticatedStreamAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await AuthenticateAsync(request, cancellationToken).ConfigureAwait(false);
        return await transport.SendStreamingAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A public auth call: 401 is <see cref="AuthError.NotAuthenticated"/>, any other non-2xx a server error.</summary>
    private async Task<byte[]> PerformAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await transport.SendAsync(request, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == 401)
        {
            throw new AuthException(AuthError.NotAuthenticated);
        }

        return response.IsSuccess ? response.Body : throw new AuthException(AuthError.ServerError, response.StatusCode);
    }

    private void CompleteSignIn(byte[] body, string? email)
    {
        var response = ProxyJson.Decode<TokenResponse>(body) ?? throw new AuthException(AuthError.InvalidResponse);
        Store(response, response.User?.Email ?? email);
        SetGoogleAccount(response.User);
        PendingOtpEmail = null;
        State = AuthState.LoggedIn;
        OnChanged();
    }

    private void Store(TokenResponse response, string? email)
    {
        try
        {
            store.Write(SecretKeys.RefreshToken, response.RefreshToken);
            store.Write(SecretKeys.AccessToken, response.AccessToken);
            store.Write(SecretKeys.AccessTokenExpiresAt, response.AccessTokenExpiresAt.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(email))
            {
                store.Write(SecretKeys.UserEmail, email);
                UserEmail = email;
            }

            if (response.User?.Id is { Length: > 0 } id)
            {
                store.Write(SecretKeys.UserId, id);
                UserId = id;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ClearTokens();
            throw;
        }
    }

    private bool TrySave(string key, string value)
    {
        try
        {
            store.Write(key, value);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Network.Warning($"[Auth] Secret write failed: {Log.Error(ex)}");
            return false;
        }
    }

    private void SetGoogleAccount(AuthUser? user) =>
        SetGoogleAccount(user?.GoogleEmail is { } googleEmail ? new GoogleAccount(googleEmail, user.Name, user.PictureUrl) : null);

    private void SetGoogleAccount(GoogleAccount? account)
    {
        GoogleAccount = account;
        if (account is not null)
        {
            TrySave(SecretKeys.GoogleAccount, JsonSerializer.Serialize(account));
        }
        else
        {
            store.Delete(SecretKeys.GoogleAccount);
        }
    }

    private void ClearTokens()
    {
        Interlocked.Increment(ref otpFlowGeneration);
        SecretKeys.DeleteAll(store);
        UserEmail = null;
        UserId = null;
        GoogleAccount = null;
        TelegramLink = null;
        PendingOtpEmail = null;
        accountRefreshedAt = null;
        CancelGoogle();
        State = AuthState.LoggedOut;
        OnChanged();
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}

// Port of: AuthService.telegramConnectURL LinkCode (Diduny/Core/Services/AuthService.swift).
internal sealed record TelegramLinkCode(string? Url);

// Port of: AuthService.checkAddEmail Failure (Diduny/Core/Services/AuthService.swift).
internal sealed record ErrorBody(string? Error);

// Port of: GoogleClient (Diduny/Core/Services/AuthService.swift). GET /auth/google/config.
internal sealed record GoogleClient(string? ClientId);

// Port of: AuthService.MessengerSignIn decoding (Diduny/Core/Services/AuthService.swift).
internal sealed record MessengerStartBody
{
    public required string LoginId { get; init; }

    public required string Url { get; init; }

    public required long ExpiresAt { get; init; }
}

// Port of: AuthService.messengerSignInVerify Failure (Diduny/Core/Services/AuthService.swift).
internal sealed record MessengerFailure(string? Reason);

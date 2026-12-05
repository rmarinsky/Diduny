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

// Port of: AuthService (Diduny/Core/Services/AuthService.swift): session, email code, refresh, logout, me.
// TODO: Google sign-in and link/unlink (signInWithGoogle, linkGoogle, unlinkGoogle, googleGrant), Telegram
// (refreshTelegramLink, telegramConnectURL, unlinkTelegram), messenger sign-in (messengerSignInStart,
// messengerSignInVerify) and email link (addEmailSend, addEmailVerify) are not ported yet (spec 07 sections 4.3, 4.5).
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

    public AuthService(ProxyTransport transport, ISecretStore store, TimeProvider? time = null)
    {
        this.transport = transport;
        this.store = store;
        this.time = time ?? TimeProvider.System;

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

    internal static JsonObject SendOtpBody(string email) => new() { ["email"] = email };

    internal static JsonObject VerifyOtpBody(string email, string otp) => new() { ["email"] = email, ["otp"] = otp };

    internal static JsonObject RefreshBody(string refreshToken) => new() { ["refreshToken"] = refreshToken };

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
        PendingOtpEmail = null;
        accountRefreshedAt = null;
        State = AuthState.LoggedOut;
        OnChanged();
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}

using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Main;

/// <summary>
/// P6 S5 (spec 11 section 10): what the Account page needs for Sign-in methods (Add an email), Telegram and
/// Notifications. The email itself comes from <see cref="IAccountSource.Email"/>; adding one raises its Changed.
/// </summary>
public interface IAccountExtrasSource
{
    /// <summary>Null until read, or while the server has no Telegram bot: the Telegram group hides.</summary>
    TelegramLink? Telegram { get; }

    /// <summary>Null until the first read: the switches stay disabled.</summary>
    IReadOnlyDictionary<NotificationKind, bool>? NotificationPrefs { get; }

    /// <summary>The last notifications read or change failed.</summary>
    bool NotificationsFailed { get; }

    /// <summary>Raised when any property changed. Any thread.</summary>
    event EventHandler? Changed;

    /// <summary>POST /auth/email/link/send. Null when sent; else the failure kind.</summary>
    Task<AuthError?> SendEmailLinkCodeAsync(string email);

    /// <summary>POST /auth/email/link/verify. Null when the email was added; else the failure kind.</summary>
    Task<AuthError?> VerifyEmailLinkAsync(string email, string code);

    /// <summary>GET /auth/me (at most once a minute): another PC may have added the email.</summary>
    Task RefreshAccountAsync();

    /// <summary>GET /telegram/link.</summary>
    Task RefreshTelegramAsync();

    /// <summary>POST /telegram/link-code: the https://t.me link to open, or null on failure. Never log it.</summary>
    Task<Uri?> CreateTelegramLinkAsync();

    /// <summary>DELETE /telegram/link; false on failure.</summary>
    Task<bool> DisconnectTelegramAsync();

    /// <summary>GET /notifications/prefs.</summary>
    Task RefreshNotificationsAsync();

    /// <summary>PUT /notifications/prefs with only this kind; the switch goes back on failure.</summary>
    Task SetNotificationAsync(NotificationKind kind, bool enabled);
}

/// <summary>The account extras on <see cref="AuthService"/> and <see cref="NotificationPrefsService"/>.</summary>
public sealed class AuthAccountExtrasSource : IAccountExtrasSource
{
    private readonly AuthService auth;
    private readonly NotificationPrefsService prefs;
    private string? accountId;

    public AuthAccountExtrasSource(AuthService auth)
    {
        this.auth = auth;
        prefs = new NotificationPrefsService(auth);
        accountId = auth.AccountId;
        prefs.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        auth.Changed += (_, _) =>
        {
            // Mac NotificationsSettingsSection: the preferences are cleared when the account id changes.
            var id = auth.IsLoggedIn ? auth.AccountId : null;
            if (id != accountId)
            {
                accountId = id;
                prefs.Reset();
            }

            Changed?.Invoke(this, EventArgs.Empty);
        };
    }

    public event EventHandler? Changed;

    public TelegramLink? Telegram => auth.TelegramLink;

    public IReadOnlyDictionary<NotificationKind, bool>? NotificationPrefs => prefs.Prefs;

    public bool NotificationsFailed => prefs.Failed;

    public Task<AuthError?> SendEmailLinkCodeAsync(string email) => RunAsync(() => auth.SendEmailLinkCodeAsync(email), "send");

    public Task<AuthError?> VerifyEmailLinkAsync(string email, string code) => RunAsync(() => auth.VerifyEmailLinkAsync(email, code), "verify");

    public Task RefreshAccountAsync() => auth.RefreshAccountAsync();

    public Task RefreshTelegramAsync() => auth.RefreshTelegramLinkAsync();

    public async Task<Uri?> CreateTelegramLinkAsync()
    {
        try
        {
            return await auth.CreateTelegramLinkCodeAsync();
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Log.Network.Warning($"[Account] telegram link code failed {Log.Error(ex)}");
            return null;
        }
    }

    public async Task<bool> DisconnectTelegramAsync()
    {
        try
        {
            await auth.UnlinkTelegramAsync();
            return true;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Log.Network.Warning($"[Account] telegram unlink failed {Log.Error(ex)}");
            return false;
        }
    }

    public Task RefreshNotificationsAsync() => prefs.RefreshAsync();

    public Task SetNotificationAsync(NotificationKind kind, bool enabled) => prefs.SetAsync(kind, enabled);

    private static bool IsExpected(Exception ex) => Core.Presentation.AccountCallMapping.IsExpected(ex);

    private static async Task<AuthError?> RunAsync(Func<Task> call, string step)
    {
        try
        {
            await call();
            return null;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Log.Network.Warning($"[Account] add email {Log.Public(step)} failed {Log.Error(ex)}");
            return ex is AuthException auth ? auth.Error : AuthError.AddEmailFailed;
        }
    }
}

/// <summary>The --main-demo fake: <c>--telegram</c> linked, <c>--telegram-off</c> not linked, otherwise no bot.</summary>
public sealed class FakeAccountExtrasSource(TelegramLink? telegram) : IAccountExtrasSource
{
    private Dictionary<NotificationKind, bool>? prefs;

    public event EventHandler? Changed;

    public TelegramLink? Telegram { get; private set; } = telegram;

    public IReadOnlyDictionary<NotificationKind, bool>? NotificationPrefs => prefs;

    public bool NotificationsFailed => false;

    /// <summary>Set by the fake account when an email is added.</summary>
    public Action<string>? EmailAdded { get; set; }

    public async Task<AuthError?> SendEmailLinkCodeAsync(string email)
    {
        await Task.Delay(400);
        return email.Contains("taken", StringComparison.Ordinal) ? AuthError.EmailTaken : null;
    }

    public async Task<AuthError?> VerifyEmailLinkAsync(string email, string code)
    {
        await Task.Delay(400);
        if (code != "123456")
        {
            return AuthError.WrongOrExpiredCode;
        }

        EmailAdded?.Invoke(email.Trim().ToLowerInvariant());
        return null;
    }

    public Task RefreshAccountAsync() => Task.CompletedTask;

    public Task RefreshTelegramAsync() => Task.CompletedTask;

    public async Task<Uri?> CreateTelegramLinkAsync()
    {
        await Task.Delay(400);
        Telegram = new TelegramLink(true, "olena_test");
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    public async Task<bool> DisconnectTelegramAsync()
    {
        await Task.Delay(400);
        Telegram = new TelegramLink(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public async Task RefreshNotificationsAsync()
    {
        await Task.Delay(200);
        prefs = new()
        {
            [NotificationKind.QuotaLow] = true,
            [NotificationKind.QuotaExhausted] = true,
            [NotificationKind.BillingFailed] = true,
            [NotificationKind.SubscriptionEnding] = true,
            [NotificationKind.News] = false,
        };
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Task SetNotificationAsync(NotificationKind kind, bool enabled)
    {
        if (prefs is not null)
        {
            prefs[kind] = enabled;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }
}

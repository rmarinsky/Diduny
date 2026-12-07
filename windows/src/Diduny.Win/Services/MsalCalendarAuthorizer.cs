using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Microsoft;
using Diduny.Win.Core.Logging;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;

namespace Diduny.Win.Services;

/// <summary>
/// P7 A (spec 12 sections 1.2, 2.2, 2.7). MSAL.NET public client for Microsoft 365 and Outlook.com calendars: the
/// sign-in runs in the system browser on an <c>http://localhost</c> loopback port, tokens come silently from the MSAL
/// cache. OPEN-QUESTION Q53: the cache is a DPAPI-protected file <c>&lt;app data&gt;\Calendar\msal.cache</c> (per
/// channel), not Credential Manager. Errors are mapped with <see cref="MicrosoftErrors.Classify"/>; logs carry only
/// MSAL error codes.
/// </summary>
public sealed class MsalCalendarAuthorizer : IMicrosoftAuthorizer
{
    public const string Authority = "https://login.microsoftonline.com/common";

    /// <summary>MSAL adds <c>openid profile offline_access</c> itself.</summary>
    private static readonly string[] Scopes = ["Calendars.Read", "User.Read"];

    private readonly IPublicClientApplication app;
    private readonly string cacheDirectory;
    private readonly Func<string> successPageText;
    private Task? cacheReady;

    public MsalCalendarAuthorizer(string clientId, string cacheDirectory, Func<nint> parentWindow, Func<string> successPageText)
    {
        this.cacheDirectory = cacheDirectory;
        this.successPageText = successPageText;
        app = PublicClientApplicationBuilder.Create(clientId)
            .WithAuthority(Authority)
            .WithRedirectUri("http://localhost")
            .WithParentActivityOrWindow(() => parentWindow())
            .Build();
    }

    public async Task<MicrosoftSignIn> SignInAsync(CancellationToken cancellationToken)
    {
        await EnsureCacheAsync();
        try
        {
            var result = await app.AcquireTokenInteractive(Scopes)
                .WithUseEmbeddedWebView(false)
                .WithPrompt(Prompt.SelectAccount)
                .WithSystemWebViewOptions(new SystemWebViewOptions { HtmlMessageSuccess = successPageText() })
                .ExecuteAsync(cancellationToken);
            return new MicrosoftSignIn(result.Account.HomeAccountId.Identifier, result.AccessToken);
        }
        catch (MsalException ex)
        {
            throw Map(ex);
        }
    }

    public async Task<string> AccessTokenAsync(string accountKey, bool forceRefresh, CancellationToken cancellationToken)
    {
        await EnsureCacheAsync();
        var account = await app.GetAccountAsync(accountKey);
        if (account is null)
        {
            Log.Network.Info($"msal account missing");
            throw new CalendarReadException(CalendarReadError.SignInAgain);
        }

        try
        {
            var result = await app.AcquireTokenSilent(Scopes, account).WithForceRefresh(forceRefresh).ExecuteAsync(cancellationToken);
            return result.AccessToken;
        }
        catch (MsalUiRequiredException ex)
        {
            Log.Network.Info($"msal silent needs sign-in error={Log.Public(ex.ErrorCode)}");
            throw new CalendarReadException(MicrosoftErrors.Classify(ex.ErrorCode, ex.Message) == CalendarReadError.AdminConsentRequired
                ? CalendarReadError.AdminConsentRequired
                : CalendarReadError.SignInAgain);
        }
        catch (MsalException ex)
        {
            throw Map(ex);
        }
    }

    public async Task RemoveAsync(string accountKey, CancellationToken cancellationToken)
    {
        await EnsureCacheAsync();
        if (await app.GetAccountAsync(accountKey) is { } account)
        {
            await app.RemoveAsync(account);
        }
    }

    private static CalendarReadException Map(MsalException ex)
    {
        var error = MicrosoftErrors.Classify(ex.ErrorCode, ex.Message);
        Log.Network.Info($"msal failed error={Log.Public(ex.ErrorCode)} mapped={error}");
        return new CalendarReadException(error);
    }

    /// <summary>Registers the DPAPI file cache once (MsalCacheHelper; DPAPI current user is the Windows default).</summary>
    private Task EnsureCacheAsync() => cacheReady ??= RegisterCacheAsync();

    private async Task RegisterCacheAsync()
    {
        try
        {
            Directory.CreateDirectory(cacheDirectory);
            var properties = new StorageCreationPropertiesBuilder("msal.cache", cacheDirectory).Build();
            var helper = await MsalCacheHelper.CreateAsync(properties);
            helper.RegisterCache(app.UserTokenCache);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MsalCachePersistenceException)
        {
            // Tokens stay in memory for this run; the next start asks for sign-in again.
            Log.App.Info($"msal cache unavailable {Log.Error(ex)}");
        }
    }
}

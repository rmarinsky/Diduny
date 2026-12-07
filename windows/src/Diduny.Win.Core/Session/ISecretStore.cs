namespace Diduny.Win.Core.Session;

/// <summary>
/// Secrets (spec 08 section 10). Windows: Credential Manager, one generic credential per key, target
/// <c>Diduny/&lt;channel&gt;/&lt;key&gt;</c>. Never log a token, an email or a Google account.
/// </summary>
public interface ISecretStore
{
    string? Read(string key);

    void Write(string key, string value);

    void Delete(string key);
}

// Port of: SessionKeychainStore keys (spec 08 section 10).
public static class SecretKeys
{
    public const string AccessToken = "auth_access_token";
    public const string RefreshToken = "auth_refresh_token";
    public const string AccessTokenExpiresAt = "auth_access_token_expires_at";
    public const string UserEmail = "auth_user_email";
    public const string UserId = "auth_user_id";
    public const string GoogleAccount = "auth_google_account";

    public static readonly IReadOnlyList<string> All =
        [AccessToken, RefreshToken, AccessTokenExpiresAt, UserEmail, UserId, GoogleAccount];

    /// <summary>Sign-out and reset delete every key.</summary>
    public static void DeleteAll(ISecretStore store)
    {
        foreach (var key in All)
        {
            store.Delete(key);
        }
    }

    /// <summary>A session is complete only with the access token, the refresh token and the expiry.</summary>
    public static bool HasCompleteSession(ISecretStore store) =>
        store.Read(AccessToken) is { Length: > 0 }
        && store.Read(RefreshToken) is { Length: > 0 }
        && store.Read(AccessTokenExpiresAt) is { Length: > 0 };
}

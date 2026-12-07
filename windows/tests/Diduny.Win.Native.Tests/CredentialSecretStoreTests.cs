using Diduny.Win.Core.Session;
using Diduny.Win.Native.Security;

namespace Diduny.Win.Native.Tests;

/// <summary>Spec 08 section 10 on the real Credential Manager, under a throw-away channel name.</summary>
public sealed class CredentialSecretStoreTests : IDisposable
{
    private readonly CredentialSecretStore store = new("test-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => SecretKeys.DeleteAll(store);

    [Fact]
    public void Write_read_delete_round_trip_with_the_spec_target_name()
    {
        Assert.StartsWith("Diduny/test-", store.Target(SecretKeys.AccessToken), StringComparison.Ordinal);
        Assert.EndsWith("/auth_access_token", store.Target(SecretKeys.AccessToken), StringComparison.Ordinal);
        Assert.Null(store.Read(SecretKeys.AccessToken));
        store.Write(SecretKeys.AccessToken, "token-ї-" + new string('x', 2000));
        Assert.Equal("token-ї-" + new string('x', 2000), store.Read(SecretKeys.AccessToken));
        store.Delete(SecretKeys.AccessToken);
        Assert.Null(store.Read(SecretKeys.AccessToken));
        store.Delete(SecretKeys.AccessToken); // a missing key is not an error
    }

    [Fact]
    public void A_session_is_complete_only_with_both_tokens_and_the_expiry()
    {
        store.Write(SecretKeys.AccessToken, "a");
        store.Write(SecretKeys.RefreshToken, "r");
        Assert.False(SecretKeys.HasCompleteSession(store));
        store.Write(SecretKeys.AccessTokenExpiresAt, "1767225600000");
        Assert.True(SecretKeys.HasCompleteSession(store));
        SecretKeys.DeleteAll(store);
        Assert.All(SecretKeys.All, k => Assert.Null(store.Read(k)));
    }

    [Fact]
    public void A_value_larger_than_a_blob_is_refused() =>
        Assert.Throws<ArgumentException>(() => store.Write(SecretKeys.AccessToken, new string('x', CredentialSecretStore.MaxBlobBytes + 1)));
}

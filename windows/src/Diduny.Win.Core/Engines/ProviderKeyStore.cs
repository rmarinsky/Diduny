using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Engines;

public enum ProviderKeyStoreError
{
    EmptyKey,
    StoreFailed,
}

/// <summary>Never carries the key: only the error kind.</summary>
public sealed class ProviderKeyStoreException(ProviderKeyStoreError error) : Exception(error.ToString())
{
    public ProviderKeyStoreError Error { get; } = error;
}

// Port of: ProviderKeyStore (Diduny/Core/Providers/ProviderKeyStore.swift)
/// <summary>
/// Own API keys, one secret per provider: Credential Manager target <c>Diduny/&lt;channel&gt;/byok.&lt;id&gt;.apiKey</c>
/// (spec 10 §8.5). Keys are never logged and never put in error values.
/// </summary>
public sealed class ProviderKeyStore(ISecretStore backend)
{
    public static string Account(string providerId) => $"byok.{providerId}.apiKey";

    public void Save(string key, string providerId)
    {
        ArgumentNullException.ThrowIfNull(key);
        var trimmed = key.Trim();
        if (trimmed.Length == 0)
        {
            throw new ProviderKeyStoreException(ProviderKeyStoreError.EmptyKey);
        }

        try
        {
            backend.Write(Account(providerId), trimmed);
        }
        catch (Exception ex) when (ex is not ProviderKeyStoreException)
        {
            throw new ProviderKeyStoreException(ProviderKeyStoreError.StoreFailed);
        }
    }

    public string? Key(string providerId) => backend.Read(Account(providerId)) is { Length: > 0 } key ? key : null;

    public bool HasKey(string providerId) => Key(providerId) is not null;

    /// <summary>Deletes the key and moves modes that used this provider back to their default. Returns the affected
    /// keys. Pending remote deletes are not touched.</summary>
    public IReadOnlyList<string> Remove(string providerId, ModeDefaults defaults)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        Delete(providerId);
        return defaults.ResetModes(providerId);
    }

    /// <summary>Deletes the key only; modes keep their engine (a key that was just rejected on save).</summary>
    public void Delete(string providerId) => backend.Delete(Account(providerId));

    public string? MaskedKey(string providerId) => Key(providerId) is { } key ? Mask(key) : null;

    /// <summary>8 dots, then the last 4 characters when the key is longer than 8.</summary>
    public static string Mask(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return new string('•', 8) + (key.Length > 8 ? key[^4..] : string.Empty);
    }
}

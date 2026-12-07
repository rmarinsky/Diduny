using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Engines.ElevenLabs;

// Port of: ElevenLabsAccountChecking (Diduny/Features/Settings/Providers/ElevenLabsKeyModel.swift)
/// <summary>The two ElevenLabs account calls the key UI makes; tests use a fake.</summary>
public interface IElevenLabsAccount
{
    Task<ProviderHealth> TestConnectionAsync(string apiKey, CancellationToken cancellationToken = default);

    Task<ProviderUsage> FetchUsageAsync(string apiKey, CancellationToken cancellationToken = default);
}

/// <summary>Adapts <see cref="ElevenLabsAccountService"/> to <see cref="IElevenLabsAccount"/>.</summary>
public sealed class ElevenLabsAccount(ElevenLabsAccountService service) : IElevenLabsAccount
{
    public Task<ProviderHealth> TestConnectionAsync(string apiKey, CancellationToken cancellationToken = default) =>
        service.TestConnectionAsync(apiKey, cancellationToken);

    public Task<ProviderUsage> FetchUsageAsync(string apiKey, CancellationToken cancellationToken = default) =>
        service.FetchUsageAsync(apiKey, cancellationToken);
}

// Port of: KeyConnection
public enum KeyConnectionKind
{
    NotTested,
    Testing,
    Works,
    Failed,
}

public readonly record struct KeyConnection(KeyConnectionKind Kind, string Plan = "", ElevenLabsErrorKind? Error = null);

// Port of: KeyUsage
public enum KeyUsageKind
{
    Loading,
    Loaded,
    Unavailable,
}

public readonly record struct KeyUsage(KeyUsageKind Kind, ProviderUsage? Usage = null);

// Port of: KeyPopupState
/// <summary>The key popup: Key with Replace, Connection with Test, Used this month, and Remove that asks first.</summary>
public sealed class KeyPopupState
{
    private readonly ProviderKeyStore keys;
    private readonly string providerId;
    private readonly IElevenLabsAccount account;
    private readonly ModeDefaults defaults;

    public KeyPopupState(ProviderKeyStore keys, IElevenLabsAccount account, ModeDefaults defaults, string providerId = MeetingEngineIds.ElevenLabs)
    {
        ArgumentNullException.ThrowIfNull(keys);
        this.keys = keys;
        this.account = account;
        this.defaults = defaults;
        this.providerId = providerId;
        MaskedKey = keys.MaskedKey(providerId);
    }

    public string? MaskedKey { get; private set; }

    public KeyConnection Connection { get; private set; } = new(KeyConnectionKind.NotTested);

    public KeyUsage Usage { get; private set; } = new(KeyUsageKind.Loading);

    public bool IsReplacing { get; private set; }

    public string Replacement { get; set; } = string.Empty;

    public bool ReplaceFailed { get; private set; }

    /// <summary>After the first click on Remove: the button reads "Remove the key" and "Keep" appears.</summary>
    public bool RemoveArmed { get; private set; }

    /// <summary>One subscription call fills both Connection and Used this month.</summary>
    public async Task RefreshAsync()
    {
        if (keys.Key(providerId) is not { } key)
        {
            return;
        }

        Connection = new(KeyConnectionKind.Testing);
        Usage = new(KeyUsageKind.Loading);
        try
        {
            var value = await account.FetchUsageAsync(key).ConfigureAwait(true);
            Connection = new(KeyConnectionKind.Works, value.PlanName);
            Usage = new(KeyUsageKind.Loaded, value);
        }
        catch (ElevenLabsException ex) when (ex.Kind == ElevenLabsErrorKind.UserReadNotGranted)
        {
            // Works for transcription; credits need the User (read) permission.
            Connection = new(KeyConnectionKind.Works);
            Usage = new(KeyUsageKind.Unavailable);
        }
        catch (ElevenLabsException ex)
        {
            Connection = new(KeyConnectionKind.Failed, Error: ex.Kind);
            Usage = new(KeyUsageKind.Unavailable);
        }
        catch (HttpRequestException)
        {
            Connection = new(KeyConnectionKind.Failed, Error: ElevenLabsErrorKind.Network);
            Usage = new(KeyUsageKind.Unavailable);
        }
    }

    public async Task TestAsync()
    {
        if (keys.Key(providerId) is not { } key)
        {
            return;
        }

        Connection = new(KeyConnectionKind.Testing);
        var health = await account.TestConnectionAsync(key).ConfigureAwait(true);
        Connection = health.Ok
            ? new(KeyConnectionKind.Works, health.PlanName)
            : new(KeyConnectionKind.Failed, Error: health.Failure?.Kind ?? ElevenLabsErrorKind.Unknown);
    }

    public void BeginReplace()
    {
        Replacement = string.Empty;
        ReplaceFailed = false;
        IsReplacing = true;
    }

    public void CancelReplace()
    {
        Replacement = string.Empty;
        IsReplacing = false;
    }

    public bool CanSaveReplacement => !string.IsNullOrWhiteSpace(Replacement);

    /// <summary>Checks the new key as Add does; ElevenLabs rejecting it restores the old key and keeps the field open.</summary>
    public async Task SaveReplacementAsync()
    {
        if (!CanSaveReplacement)
        {
            return;
        }

        var previous = keys.Key(providerId);
        try
        {
            keys.Save(Replacement, providerId);
        }
        catch (ProviderKeyStoreException)
        {
            ReplaceFailed = true;
            return;
        }

        Connection = new(KeyConnectionKind.Testing);
        var health = await account.TestConnectionAsync(keys.Key(providerId) ?? string.Empty).ConfigureAwait(true);
        if (health.Failure?.Kind == ElevenLabsErrorKind.InvalidKey)
        {
            if (previous is not null)
            {
                keys.Save(previous, providerId);
            }

            Connection = new(KeyConnectionKind.Failed, Error: ElevenLabsErrorKind.InvalidKey);
            return;
        }

        CancelReplace();
        MaskedKey = keys.MaskedKey(providerId);
        await RefreshAsync().ConfigureAwait(true);
    }

    public void ArmRemove() => RemoveArmed = true;

    public void Keep() => RemoveArmed = false;

    /// <summary>Second click: erases the key and sends the modes that used it back to Diduny Cloud.</summary>
    public IReadOnlyList<string> ConfirmRemove()
    {
        if (!RemoveArmed)
        {
            return [];
        }

        RemoveArmed = false;
        var affected = keys.Remove(providerId, defaults);
        MaskedKey = null;
        return affected;
    }

    /// <summary>The popup closed: an armed remove and an open replace do not survive.</summary>
    public void PopupClosed()
    {
        RemoveArmed = false;
        CancelReplace();
    }
}

// Port of: AddKeyState
public enum AddKeyPhase
{
    Idle,
    Checking,
    Invalid,
    StoreFailed,
    Saved,
}

/// <summary>"Add ElevenLabs": field and Save, shown only without a key. Save stores the key, checks it, and drops it
/// again when ElevenLabs rejects it.</summary>
public sealed class AddKeyState(ProviderKeyStore keys, IElevenLabsAccount account, RemoteDeletionQueue? remoteDeletes = null, string providerId = MeetingEngineIds.ElevenLabs)
{
    public string Input { get; set; } = string.Empty;

    public AddKeyPhase Phase { get; private set; }

    public bool CanSave => Phase != AddKeyPhase.Checking && !string.IsNullOrWhiteSpace(Input);

    /// <summary>true when the key is kept. A network failure keeps the key.</summary>
    public async Task<bool> SaveAsync()
    {
        if (!CanSave)
        {
            return false;
        }

        try
        {
            keys.Save(Input, providerId);
        }
        catch (ProviderKeyStoreException)
        {
            Phase = AddKeyPhase.StoreFailed;
            return false;
        }

        Phase = AddKeyPhase.Checking;
        var health = await account.TestConnectionAsync(keys.Key(providerId) ?? string.Empty).ConfigureAwait(true);
        if (health.Failure?.Kind == ElevenLabsErrorKind.InvalidKey)
        {
            keys.Delete(providerId);
            Phase = AddKeyPhase.Invalid;
            return false;
        }

        Input = string.Empty;
        Phase = AddKeyPhase.Saved;
        remoteDeletes?.ResetAuthNotice(providerId);
        return true;
    }
}

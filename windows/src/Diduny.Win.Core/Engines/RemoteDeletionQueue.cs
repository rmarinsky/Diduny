using System.Text.Json;
using System.Text.Json.Serialization;

namespace Diduny.Win.Core.Engines;

// Port of: PendingRemoteDelete (Diduny/Core/Providers/RemoteDeletionQueue.swift)
/// <summary>One pending remote delete: only ids and retry state, no transcript, audio or key.</summary>
public sealed record PendingRemoteDelete(
    [property: JsonPropertyName("providerID")] string ProviderId,
    [property: JsonPropertyName("remoteID")] string RemoteId,
    [property: JsonPropertyName("attempts")] int Attempts,
    [property: JsonPropertyName("nextAttemptAt")] DateTimeOffset NextAttemptAt);

public enum RemoteDeleteResult
{
    /// <summary>2xx.</summary>
    Deleted,

    /// <summary>404: already gone, counts as done.</summary>
    NotFound,

    /// <summary>401/403: the key cannot delete; drop and notify once.</summary>
    Unauthorized,

    /// <summary>5xx, 429, network: keep with backoff.</summary>
    RetryLater,
}

public interface IRemoteTranscriptDeleter
{
    Task<RemoteDeleteResult> DeleteTranscriptAsync(string remoteId, string apiKey);
}

// Port of: RemoteDeletionQueue (Diduny/Core/Providers/RemoteDeletionQueue.swift)
/// <summary>
/// Persisted queue of provider-side transcript deletes (<c>%LOCALAPPDATA%\Diduny\pending-remote-deletes.json</c>, a
/// fixed folder, spec 08 §2). Never blocks paste or save: callers enqueue and move on.
/// </summary>
public sealed class RemoteDeletionQueue
{
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(3600);
    public static readonly TimeSpan BaseBackoff = TimeSpan.FromSeconds(5);

    private readonly string filePath;
    private readonly IReadOnlyDictionary<string, IRemoteTranscriptDeleter> deleters;
    private readonly Func<string, string?> apiKey;
    private readonly Func<DateTimeOffset> now;
    private readonly Action<string> onAuthFailure;
    private readonly HashSet<string> notifiedProviders = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly List<PendingRemoteDelete> pending;

    public RemoteDeletionQueue(
        string filePath,
        IReadOnlyDictionary<string, IRemoteTranscriptDeleter> deleters,
        Func<string, string?> apiKey,
        Func<DateTimeOffset>? now = null,
        Action<string>? onAuthFailure = null)
    {
        this.filePath = filePath;
        this.deleters = deleters;
        this.apiKey = apiKey;
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.onAuthFailure = onAuthFailure ?? (_ => { });
        pending = Load(filePath);
    }

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Diduny", "pending-remote-deletes.json");

    public IReadOnlyList<PendingRemoteDelete> Pending
    {
        get
        {
            gate.Wait();
            try
            {
                return [.. pending];
            }
            finally
            {
                gate.Release();
            }
        }
    }

    public void Enqueue(string providerId, string remoteId)
    {
        gate.Wait();
        try
        {
            if (pending.Any(e => e.ProviderId == providerId && e.RemoteId == remoteId))
            {
                return;
            }

            pending.Add(new PendingRemoteDelete(providerId, remoteId, 0, now()));
            Persist();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Call after a new valid key is saved so the next auth failure notifies again.</summary>
    public void ResetAuthNotice(string providerId)
    {
        gate.Wait();
        try
        {
            notifiedProviders.Remove(providerId);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Attempts every due entry whose provider has a key. Entries without a key are kept untouched.</summary>
    public async Task ProcessAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var entry in pending.Where(e => e.NextAttemptAt <= now()).ToList())
            {
                if (!deleters.TryGetValue(entry.ProviderId, out var deleter) || apiKey(entry.ProviderId) is not { } key)
                {
                    continue;
                }

                Apply(await deleter.DeleteTranscriptAsync(entry.RemoteId, key).ConfigureAwait(false), entry);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private void Apply(RemoteDeleteResult result, PendingRemoteDelete entry)
    {
        var index = pending.IndexOf(entry);
        if (index < 0)
        {
            return;
        }

        switch (result)
        {
            case RemoteDeleteResult.Deleted or RemoteDeleteResult.NotFound:
                pending.RemoveAt(index);
                break;
            case RemoteDeleteResult.Unauthorized:
                pending.RemoveAt(index);
                if (notifiedProviders.Add(entry.ProviderId))
                {
                    onAuthFailure(entry.ProviderId);
                }

                break;
            default:
                var attempts = entry.Attempts + 1;
                var delay = TimeSpan.FromSeconds(Math.Min(MaxBackoff.TotalSeconds, BaseBackoff.TotalSeconds * Math.Pow(2, attempts - 1)));
                pending[index] = entry with { Attempts = attempts, NextAttemptAt = now() + delay };
                break;
        }

        Persist();
    }

    private static List<PendingRemoteDelete> Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<List<PendingRemoteDelete>>(File.ReadAllBytes(path)) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Persist()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            var tmp = filePath + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(pending));
            File.Move(tmp, filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The queue stays in memory; the next persist retries. No ids or content logged.
        }
    }
}

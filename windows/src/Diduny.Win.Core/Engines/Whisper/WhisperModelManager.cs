using System.Collections.Concurrent;
using System.Security.Cryptography;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Engines.Whisper;

public enum WhisperDownloadError
{
    /// <summary>A non-2xx answer or a broken connection.</summary>
    Failed,

    /// <summary>"The downloaded model is damaged. Try again."</summary>
    Damaged,

    /// <summary>"Not enough disk space."</summary>
    DiskSpace,
}

// Port of: WhisperModelManager (Diduny/Core/Whisper/WhisperModelManager.swift), spec 10 §9.4.
/// <summary>
/// Downloads, checks and deletes Whisper models in <c>%LOCALAPPDATA%\Diduny\models\</c>. The download writes
/// <c>&lt;name&gt;.bin.partial</c>, hashes while writing and moves the file in place only when the SHA-256 matches.
/// One download per model; several models may download at once. No resume (the Mac has none).
/// </summary>
public sealed class WhisperModelManager : IWhisperModelStore
{
    private readonly SettingsStore settings;
    private readonly HttpClient http;
    private readonly Func<string, long?> freeBytes;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> active = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, double> progress = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, WhisperDownloadError> errors = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> downloaded = new(StringComparer.Ordinal);

    /// <param name="freeBytes">Free bytes of the drive that holds a folder; null when unknown.</param>
    public WhisperModelManager(SettingsStore settings, HttpClient http, string? directory = null, Func<string, long?>? freeBytes = null)
    {
        this.settings = settings;
        this.http = http;
        Directory = directory ?? WhisperModelCatalog.DefaultModelsDirectory;
        this.freeBytes = freeBytes ?? DriveFreeBytes;
        System.IO.Directory.CreateDirectory(Directory);
        Refresh();
    }

    /// <summary>Any state change: progress, finish, error, delete. Raised on a worker thread.</summary>
    public event Action? Changed;

    public string Directory { get; }

    /// <summary>Tests replace the catalog hash.</summary>
    internal Func<WhisperModel, string> ExpectedSha256 { get; init; } = m => m.Sha256;

    public IReadOnlySet<string> Downloaded => downloaded.Keys.ToHashSet(StringComparer.Ordinal);

    public WhisperState State => new(Downloaded, settings.SelectedWhisperModel);

    public string ModelPath(WhisperModel model) => Path.Combine(Directory, model.FileName);

    public bool IsDownloaded(WhisperModel model) => downloaded.ContainsKey(model.Name);

    public bool IsDownloading(WhisperModel model) => active.ContainsKey(model.Name);

    /// <summary>0...1 while downloading; null otherwise.</summary>
    public double? Progress(WhisperModel model) => progress.TryGetValue(model.Name, out var value) ? value : null;

    public WhisperDownloadError? Error(WhisperModel model) => errors.TryGetValue(model.Name, out var error) ? error : null;

    /// <summary>The selected model when it is downloaded.</summary>
    public WhisperModel? SelectedModel() =>
        WhisperModelCatalog.Find(settings.SelectedWhisperModel) is { } model && IsDownloaded(model) ? model : null;

    /// <summary>Rebuilds the downloaded list from the folder: catalog names only, <c>.partial</c> ignored.</summary>
    public void Refresh()
    {
        downloaded.Clear();
        foreach (var model in WhisperModelCatalog.All.Where(m => File.Exists(ModelPath(m))))
        {
            downloaded[model.Name] = 0;
        }
    }

    /// <summary>Downloads <paramref name="model"/>; completes when it is done, failed or cancelled. A second call for a
    /// model that downloads already returns at once.</summary>
    public async Task DownloadAsync(WhisperModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        using var cancel = new CancellationTokenSource();
        if (!active.TryAdd(model.Name, cancel))
        {
            return;
        }

        errors.TryRemove(model.Name, out _);
        progress[model.Name] = 0;
        Changed?.Invoke();
        var partial = ModelPath(model) + ".partial";
        Log.Transcription.Info($"Model download started: {Log.Public(model.Name)}");
        try
        {
            if (freeBytes(Directory) is long free && free < model.SizeBytes + (model.SizeBytes / 10))
            {
                Log.Transcription.Warning($"Model download refused: disk space");
                errors[model.Name] = WhisperDownloadError.DiskSpace;
                return;
            }

            await DownloadFileAsync(model, partial, cancel.Token).ConfigureAwait(false);
            File.Move(partial, ModelPath(model), overwrite: true);
            downloaded[model.Name] = 0;
            if (settings.SelectedWhisperModel.Length == 0)
            {
                settings.SelectedWhisperModel = model.Name;
            }

            Log.Transcription.Info($"Model download done: {Log.Public(model.Name)}");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Log.Transcription.Info($"Model download cancelled: {Log.Public(model.Name)}");
        }
        catch (ModelDamagedException)
        {
            Log.Transcription.Error($"Model download damaged: {Log.Public(model.Name)}");
            errors[model.Name] = WhisperDownloadError.Damaged;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            Log.Transcription.Error($"Model download failed: {Log.Public(model.Name)} {Log.Error(ex)}");
            errors[model.Name] = WhisperDownloadError.Failed;
        }
        finally
        {
            TryDelete(partial);
            active.TryRemove(model.Name, out _);
            progress.TryRemove(model.Name, out _);
            Changed?.Invoke();
        }
    }

    private async Task DownloadFileAsync(WhisperModel model, string partial, CancellationToken token)
    {
        using var response = await http.GetAsync(model.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            Log.Transcription.Error($"Model download HTTP {(int)response.StatusCode}");
            throw new HttpRequestException(null, null, response.StatusCode);
        }

        var total = response.Content.Headers.ContentLength;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using (source.ConfigureAwait(false))
        {
            var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            await using (target.ConfigureAwait(false))
            {
                var buffer = new byte[1 << 20];
                long written = 0;
                var lastReported = -1;
                int read;
                while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    written += read;
                    if (total is > 0)
                    {
                        var fraction = Math.Min(1, (double)written / total.Value);
                        progress[model.Name] = fraction;
                        var percent = (int)(fraction * 100);
                        if (percent != lastReported)
                        {
                            lastReported = percent;
                            Changed?.Invoke();
                        }
                    }
                }

                if (total is long expected && written != expected)
                {
                    throw new IOException("short download");
                }
            }
        }

        if (!string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), ExpectedSha256(model), StringComparison.Ordinal))
        {
            throw new ModelDamagedException();
        }
    }

    public string SelectedModelName
    {
        get => settings.SelectedWhisperModel;
        set
        {
            settings.SelectedWhisperModel = value;
            Changed?.Invoke();
        }
    }

    public ModelDownloadState StateOf(WhisperModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (IsDownloading(model))
        {
            return new(ModelDownloadKind.Downloading, Progress(model) ?? 0);
        }

        if (Error(model) is { } error)
        {
            return new(ModelDownloadKind.Failed, Error: error);
        }

        return new(IsDownloaded(model) ? ModelDownloadKind.Downloaded : ModelDownloadKind.NotDownloaded);
    }

    /// <summary>Starts <see cref="DownloadAsync"/> without waiting; the page follows <see cref="Changed"/>.</summary>
    public void Download(WhisperModel model) => _ = DownloadAsync(model);

    /// <summary>Cancels a download: the partial file is deleted, no error is shown.</summary>
    public void Cancel(WhisperModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (active.TryGetValue(model.Name, out var cancel))
        {
            cancel.Cancel();
        }
    }

    /// <summary>Removes the file; a selected model leaves the selection empty.</summary>
    public void Delete(WhisperModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Cancel(model);
        TryDelete(ModelPath(model));
        downloaded.TryRemove(model.Name, out _);
        errors.TryRemove(model.Name, out _);
        if (settings.SelectedWhisperModel == model.Name)
        {
            settings.SelectedWhisperModel = string.Empty;
        }

        Log.Transcription.Info($"Model deleted: {Log.Public(model.Name)}");
        Changed?.Invoke();
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Kept: removed on the next download.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    private static long? DriveFreeBytes(string directory)
    {
        try
        {
            return Path.GetPathRoot(Path.GetFullPath(directory)) is { Length: > 0 } root ? new DriveInfo(root).AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed class ModelDamagedException() : Exception("damaged");
}

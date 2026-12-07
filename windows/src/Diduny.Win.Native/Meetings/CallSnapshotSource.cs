using System.Diagnostics;
using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings.Detection;

namespace Diduny.Win.Native.Meetings;

/// <summary>One call scan with its cost (spec 11 section 7.2: under 20 ms; logged as a count only).</summary>
public sealed record CallScan(CallSnapshot Snapshot, IReadOnlyList<AppSignal> Signals, double Milliseconds, bool UsedConsentStore, int Processes);

// Port of: MeetingJoinMonitor.captureSignals (Diduny/Core/Services/MeetingJoinMonitor.swift)
/// <summary>
/// The Windows snapshot of the call detector: audio sessions (or the ConsentStore fallback), then, only when a supported
/// app makes sound, the windows. Runs on the thread pool, never on the hook or UI thread. Nothing it reads is logged
/// except counts and milliseconds.
/// </summary>
public static class CallSnapshotSource
{
    private static int scans;

    /// <summary>Scans run in this process (the setting-off check: the count stops growing).</summary>
    public static int ScanCount => Volatile.Read(ref scans);

    /// <summary>The <see cref="MeetingJoinMonitor"/> snapshot: one scan on the thread pool.</summary>
    public static Task<IReadOnlyList<AppSignal>> CaptureAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Scan().Signals, cancellationToken);

    public static CallScan Scan()
    {
        var watch = Stopwatch.StartNew();
        var processes = ProcessTable.Capture();
        IReadOnlyList<CallAudioProcess> audio;
        var consent = false;
        try
        {
            audio = AudioSessionScanner.Scan(processes);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Log.Audio.Warning($"call scan: audio sessions unavailable {Log.Error(ex)}, reading the ConsentStore");
            audio = ConsentStoreMicReader.Read();
            consent = true;
        }

        var snapshot = CallSignals.HasAudioCandidate(audio, supportsProcessActivity: true, systemInputActive: false)
            ? new CallSnapshot(audio, CallWindowScanner.Scan(processes))
            : new CallSnapshot(audio, []);
        var signals = CallSignals.From(snapshot);
        var ms = watch.Elapsed.TotalMilliseconds;
        var count = Interlocked.Increment(ref scans);
        if (ms > 20)
        {
            Log.Audio.Info($"call scan slow ms={ms:0.0} processes={processes.Count} audio={audio.Count} windows={snapshot.Windows.Count}");
        }
        else if (count % 300 == 1)
        {
            Log.Audio.Debug($"call scan ms={ms:0.0} processes={processes.Count} audio={audio.Count} windows={snapshot.Windows.Count} scans={count}");
        }

        return new CallScan(snapshot, signals, ms, consent, processes.Count);
    }
}

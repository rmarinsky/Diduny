using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Diduny.Win.Native.Audio;
using Diduny.Win.Native.Clipboard;

// P0 spike runner. Commands:
//   keys "<script>"            inject unmarked key events (the hook treats them like a keyboard). Script tokens:
//                              down:<key> up:<key> tap:<key> wait:<ms>. Keys: ralt lalt rctrl lctrl rshift lshift esc enter
//                              lwin, letters a-z, or vk:0xNN / sc:0xNN.
//   loopback <seconds> <out.wav>   full-system loopback with silence fill; prints wall vs file length
//   paste "<text>" <delayMs>   after the delay, copy (excluded from history) and Ctrl+V into the window in front
//   fg                         print the process name of the window in front
//   clipboard                  print the clipboard text length and which exclusion formats are present
//   mic <seconds> <out.wav> [deviceId]   record the microphone as 16 kHz mono s16le; prints duration and peak level
//   mics                       print how many capture devices are active (names are private)
//   integrity <pid>            print the integrity level of a process and whether SendInput may reach it
//   calls [seconds]            P6 call detection: each second, the supported apps with audio (input/output), their call
//                              windows (never the titles), the valid signals and the scan time
Log.AddSink(new ConsoleSink());
var command = args.Length > 0 ? args[0] : "help";
switch (command)
{
    case "keys":
        Keys.Run(args[1]);
        break;
    case "loopback":
        {
            var seconds = double.Parse(args[1], CultureInfo.InvariantCulture);
            using var capture = new LoopbackCapture(args[2]);
            capture.Start();
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
            var s = capture.Stop();
            Console.WriteLine($"rate={s.SampleRate} channels={s.Channels} packets={s.Packets} audioFrames={s.AudioFrames} silenceFrames={s.SilenceFramesFilled} discontinuities={s.Discontinuities} clockAnomalies={s.ClockAnomalies}");
            Console.WriteLine($"wall={s.WallSeconds:0.000}s file={s.FileSeconds:0.000}s diff={(s.FileSeconds - s.WallSeconds) * 1000:0.0}ms");
            break;
        }
    case "mics":
        Console.WriteLine($"capture devices={MicCapture.ListDevices().Count}");
        break;
    case "mic":
        {
            var seconds = double.Parse(args[1], CultureInfo.InvariantCulture);
            using var writer = new Diduny.Win.Core.Audio.Pcm16WavWriter(args[2]);
            using var mic = new MicCapture(args.Length > 3 ? args[3] : null);
            float peak = 0;
            long buffers = 0;
            mic.Pcm16 += pcm =>
            {
                writer.Write(pcm);
                buffers++;
            };
            mic.Level += level => peak = Math.Max(peak, level);
            var started = Stopwatch.StartNew();
            mic.Start();
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
            mic.Stop(TimeSpan.FromMilliseconds(100));
            Console.WriteLine($"wall={started.Elapsed.TotalSeconds:0.000}s file={writer.DurationSeconds:0.000}s buffers={buffers} peakLevel={peak:0.00} fallback={mic.UsedFallback}");
            break;
        }
    case "paste":
        {
            Thread.Sleep(int.Parse(args[2], CultureInfo.InvariantCulture));
            var pid = PasteService.ForegroundProcessId();
            var name = Process.GetProcessById((int)pid).ProcessName;
            var result = PasteService.CopyAndPasteAsync(args[1], pid).GetAwaiter().GetResult();
            Console.WriteLine($"target={name} result={result}");
            break;
        }
    case "fg":
        Console.WriteLine($"foreground={Process.GetProcessById((int)PasteService.ForegroundProcessId()).ProcessName}");
        break;
    case "clipboard":
        Console.WriteLine($"textLength={ClipboardWriter.GetText()?.Length ?? -1} exclude={ClipboardWriter.HasFormat(ClipboardWriter.ExcludeFromMonitorFormat)} history0={ClipboardWriter.HasFormat(ClipboardWriter.CanIncludeInHistoryFormat)} cloud0={ClipboardWriter.HasFormat(ClipboardWriter.CanUploadToCloudFormat)}");
        break;
    case "history":
        {
            // Does Windows clipboard history hold an entry with this text? (P0 paste check)
            var enabled = Windows.ApplicationModel.DataTransfer.Clipboard.IsHistoryEnabled();
            var items = Windows.ApplicationModel.DataTransfer.Clipboard.GetHistoryItemsAsync().AsTask().GetAwaiter().GetResult();
            var found = 0;
            if (items.Status == Windows.ApplicationModel.DataTransfer.ClipboardHistoryItemsResultStatus.Success)
            {
                foreach (var item in items.Items)
                {
                    if (item.Content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)
                        && item.Content.GetTextAsync().AsTask().GetAwaiter().GetResult() == args[1])
                    {
                        found++;
                    }
                }
            }

            Console.WriteLine($"historyEnabled={enabled} status={items.Status} items={items.Items?.Count ?? 0} matches={found}");
            break;
        }
    case "copyplain":
        // Control case: copy without the exclusion formats.
        Console.WriteLine($"copied={ClipboardWriter.SetText(args[1], excludeFromHistory: false)}");
        break;
    case "integrity":
        {
            var pid = uint.Parse(args[1], CultureInfo.InvariantCulture);
            Console.WriteLine($"target=0x{PasteService.IntegrityLevelOf(pid) ?? 0:X} own=0x{PasteService.IntegrityLevelOf((uint)Environment.ProcessId) ?? 0:X} canSend={PasteService.CanSendInputTo(pid)}");
            break;
        }
    case "calls":
        {
            var seconds = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 30;
            for (var i = 0; i < seconds; i++)
            {
                var scan = Diduny.Win.Native.Meetings.CallSnapshotSource.Scan();
                var audio = string.Join(", ", scan.Snapshot.Audio
                    .Where(a => Diduny.Win.Core.Meetings.Detection.CallApps.IsSupported(a.ImageName))
                    .Select(a => $"{Path.GetFileNameWithoutExtension(a.ImageName).ToLowerInvariant()} {(a.InputActive ? "input" : string.Empty)}{(a.InputActive && a.OutputActive ? "+" : string.Empty)}{(a.OutputActive ? "output" : string.Empty)}"));
                var windows = string.Join(", ", scan.Snapshot.Windows
                    .Where(w => Diduny.Win.Core.Meetings.Detection.CallSignals.IsCallWindow(w.ImageName, w.Title))
                    .Select(w => $"{Path.GetFileNameWithoutExtension(w.ImageName).ToLowerInvariant()} call window{(w.IsForeground ? " (front)" : string.Empty)}"));
                var signals = string.Join(", ", scan.Signals.Select(s => $"{Diduny.Win.Core.Meetings.Detection.CallClients.RawValue(s.Client)}{(s.IsBrowser ? " browser" : string.Empty)}"));
                Console.WriteLine($"ms={scan.Milliseconds:0.0} processes={scan.Processes} consentStore={scan.UsedConsentStore} audio=[{audio}] windows=[{windows}] signals=[{signals}]");
                Thread.Sleep(1000);
            }

            break;
        }
    default:
        Console.WriteLine("commands: keys, loopback, paste, clipboard, integrity");
        break;
}

internal sealed class ConsoleSink : ILogSink
{
    public void Write(DateTimeOffset time, string category, LogLevel level, string message) =>
        Console.WriteLine($"{time:HH:mm:ss.fff} [{level}] {category}: {message}");
}

internal static unsafe class Keys
{
    private const uint KEYEVENTF_EXTENDEDKEY = 0x1;
    private const uint KEYEVENTF_KEYUP = 0x2;

    public static void Run(string script)
    {
        foreach (var token in script.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = token.Split(':', 2);
            switch (parts[0])
            {
                case "wait":
                    Thread.Sleep(int.Parse(parts[1], CultureInfo.InvariantCulture));
                    break;
                case "down":
                    Send(parts[1], up: false);
                    break;
                case "up":
                    Send(parts[1], up: true);
                    break;
                case "tap":
                    Send(parts[1], up: false);
                    Thread.Sleep(30);
                    Send(parts[1], up: true);
                    break;
                default:
                    throw new ArgumentException($"bad token {token}");
            }

            Thread.Sleep(15);
        }
    }

    private static void Send(string key, bool up)
    {
        var (vk, scan, extended) = Resolve(key);
        var input = new INPUT
        {
            type = 1,
            ki = new KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = (ushort)scan,
                dwFlags = (up ? KEYEVENTF_KEYUP : 0) | (extended ? KEYEVENTF_EXTENDEDKEY : 0),
            },
        };
        if (SendInput(1, &input, sizeof(INPUT)) != 1)
        {
            Console.WriteLine($"SendInput failed {Marshal.GetLastPInvokeError()}");
        }
    }

    private static (uint Vk, uint Scan, bool Extended) Resolve(string key) => key switch
    {
        "ralt" => (0xA5, 0x38, true),
        "lalt" => (0xA4, 0x38, false),
        "rctrl" => (0xA3, 0x1D, true),
        "lctrl" => (0xA2, 0x1D, false),
        "rshift" => (0xA1, 0x36, false),
        "lshift" => (0xA0, 0x2A, false),
        "lwin" => (0x5B, 0x5B, true),
        "esc" => (0x1B, 0x01, false),
        "enter" => (0x0D, 0x1C, false),
        _ when key.StartsWith("vk:", StringComparison.Ordinal) => (Convert.ToUInt32(key[3..], 16), 0, false),
        _ when key.Length == 1 && char.IsAsciiLetter(key[0]) => (char.ToUpperInvariant(key[0]), MapVirtualKey(char.ToUpperInvariant(key[0]), 0), false),
        _ => throw new ArgumentException($"unknown key {key}"),
    };

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT* inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT
    {
        [FieldOffset(0)]
        public uint type;
        [FieldOffset(8)]
        public KEYBDINPUT ki;
    }
}

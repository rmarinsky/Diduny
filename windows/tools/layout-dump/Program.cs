using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Diduny.Win.Tools.LayoutDump;

// Spec 13 sections 1.3 and 18.2 (S1 step 1). Dumps what ToUnicodeEx types for every scan code × shift state of a
// keyboard layout, plus its dead-key compositions, to shared/papuga/layouts/<KLID>.json. Core builds a
// KeyboardLayoutMap from the file (LayoutSnapshot), so the corpus runs on Linux CI with the real Windows maps.
// The probing mirrors Diduny.Win.Native.Input.KeyboardLayouts (same scan codes, states, flags and dead-key order),
// so a map built from the file equals the live map of the same layout.
internal static unsafe partial class Program
{
    private const uint KlfNoTellShell = 0x00000080;
    private const uint MapvkVscToVkEx = 3;
    private const byte KeyDown = 0x80;
    private const ushort SpaceScanCode = 0x39;
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;

    // The same list as KeyboardLayouts.ScanCodes.
    private static readonly ushort[] ScanCodes =
        [.. Range(0x02, 0x0D), .. Range(0x10, 0x1B), .. Range(0x1E, 0x29), .. Range(0x2B, 0x35), 0x39, 0x56, 0x73, 0x7D];

    // The order of KeyboardLayoutMap.Build: AltGr outer, Shift inner.
    private static readonly (string Name, bool Shift, bool AltGr)[] States =
        [("none", false, false), ("shift", true, false), ("altGr", false, true), ("shiftAltGr", true, true)];

    private static int Main(string[] args)
    {
        var output = args.Length > 0 ? args[0] : Path.Combine(FindRepoRoot(), "shared", "papuga", "layouts");
        var klids = args.Length > 1 ? args[1..] : ["00000409", "00020422", "00000422"];
        Directory.CreateDirectory(output);

        foreach (var klid in klids)
        {
            var before = LoadedLayouts();
            var hkl = LoadKeyboardLayoutW(klid, KlfNoTellShell);
            if (hkl == 0)
            {
                Console.Error.WriteLine($"{klid}: LoadKeyboardLayout failed ({Marshal.GetLastPInvokeError()}).");
                return 1;
            }

            try
            {
                var json = Dump(klid, hkl);
                var path = Path.Combine(output, klid + ".json");
                File.WriteAllText(path, json.ReplaceLineEndings("\n"));
                Console.WriteLine($"{klid}: HKL {(ulong)hkl & 0xFFFFFFFF:X8} -> {path}");
            }
            finally
            {
                // Leave the session as it was: unload a layout this tool loaded.
                if (!before.Contains(hkl))
                {
                    UnloadKeyboardLayout(hkl);
                }
            }
        }

        return 0;
    }

    private static string Dump(string klid, nint hkl)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts\{klid}");
        var keys = new JsonArray();
        var deadKeys = new List<(ushort Code, string State, bool Shift, bool AltGr)>();

        foreach (var code in ScanCodes)
        {
            var entry = new JsonObject { ["scanCode"] = Hex(code) };
            foreach (var (name, shift, altGr) in States)
            {
                var result = Type(hkl, code, shift, altGr, clear: true);
                entry[name] = result?.Text;
                if (result is { Dead: true })
                {
                    deadKeys.Add((code, name, shift, altGr));
                }
            }

            keys.Add(entry);
        }

        var dead = new JsonArray();
        foreach (var (code, state, shift, altGr) in OrderLikeBuild(deadKeys))
        {
            var compositions = new JsonArray();
            foreach (var (nextName, nextShift, nextAltGr) in States)
            {
                foreach (var next in ScanCodes)
                {
                    // KeyboardLayouts.Build: the dead key without clearing, then the next key with clearing.
                    if (Type(hkl, code, shift, altGr, clear: false) is not { Dead: true })
                    {
                        ClearDeadKey(hkl);
                        continue;
                    }

                    var result = Type(hkl, next, nextShift, nextAltGr, clear: true);
                    if (result is { Dead: false, Text.Length: > 0 })
                    {
                        compositions.Add(new JsonObject
                        {
                            ["scanCode"] = Hex(next),
                            ["state"] = nextName,
                            ["text"] = result.Value.Text,
                        });
                    }
                }
            }

            dead.Add(new JsonObject { ["scanCode"] = Hex(code), ["state"] = state, ["compositions"] = compositions });
        }

        var root = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["klid"] = klid,
            ["name"] = key?.GetValue("Layout Text") as string,
            ["file"] = key?.GetValue("Layout File") as string,
            ["generatedBy"] = "windows/tools/layout-dump",
            ["windowsVersion"] = Environment.OSVersion.Version.ToString(),
            ["notes"] = "ToUnicodeEx output per scan code (set 1, hex) and state; null = types nothing. A key listed in "
                + "deadKeys is a dead key and its value is the spacing accent. compositions = what the next key types "
                + "right after the dead key.",
            ["keys"] = keys,
            ["deadKeys"] = dead,
        };

        return root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) + "\n";
    }

    // KeyboardLayoutMap.Build visits states AltGr-outer, Shift-inner, scan code innermost.
    private static IEnumerable<(ushort, string, bool, bool)> OrderLikeBuild(List<(ushort Code, string State, bool Shift, bool AltGr)> keys) =>
        keys.OrderBy(k => k.AltGr).ThenBy(k => k.Shift).ThenBy(k => Array.IndexOf(ScanCodes, k.Code))
            .Select(k => (k.Code, k.State, k.Shift, k.AltGr));

    private static (string Text, bool Dead)? Type(nint hkl, ushort scanCode, bool shift, bool altGr, bool clear)
    {
        var vk = MapVirtualKeyExW(scanCode, MapvkVscToVkEx, hkl);
        if (vk == 0)
        {
            return null;
        }

        var state = stackalloc byte[256];
        if (shift)
        {
            state[VkShift] = KeyDown;
        }

        if (altGr)
        {
            state[VkControl] = KeyDown;
            state[VkMenu] = KeyDown;
        }

        var buffer = stackalloc char[8];
        var result = ToUnicodeEx(vk, scanCode, state, buffer, 8, 0, hkl);
        if (result < 0)
        {
            var accent = new string(buffer, 0, 1);
            if (clear)
            {
                ClearDeadKey(hkl);
            }

            return (accent, true);
        }

        return result == 0 ? null : (new string(buffer, 0, Math.Min(result, 8)), false);
    }

    private static void ClearDeadKey(nint hkl)
    {
        var state = stackalloc byte[256];
        var buffer = stackalloc char[8];
        var vk = MapVirtualKeyExW(SpaceScanCode, MapvkVscToVkEx, hkl);
        for (var i = 0; i < 4 && ToUnicodeEx(vk, SpaceScanCode, state, buffer, 8, 0, hkl) < 0; i++)
        {
        }
    }

    private static HashSet<nint> LoadedLayouts()
    {
        var count = GetKeyboardLayoutList(0, null);
        var list = new nint[Math.Max(count, 0)];
        fixed (nint* pointer = list)
        {
            count = GetKeyboardLayoutList(list.Length, pointer);
        }

        return [.. list.Take(Math.Max(count, 0))];
    }

    private static string Hex(ushort code) => code.ToString("X2", CultureInfo.InvariantCulture);

    private static IEnumerable<ushort> Range(ushort first, ushort last) =>
        Enumerable.Range(first, last - first + 1).Select(code => (ushort)code);

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "shared", "papuga")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("shared/papuga not found above the tool.");
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint LoadKeyboardLayoutW(string klid, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnloadKeyboardLayout(nint hkl);

    [LibraryImport("user32.dll")]
    private static partial int GetKeyboardLayoutList(int count, nint* list);

    [LibraryImport("user32.dll")]
    private static partial uint MapVirtualKeyExW(uint code, uint mapType, nint hkl);

    [LibraryImport("user32.dll")]
    private static partial int ToUnicodeEx(uint vk, uint scanCode, byte* state, char* buffer, int size, uint flags, nint hkl);
}

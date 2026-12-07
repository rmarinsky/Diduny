using System.Globalization;
using Diduny.Win.Core.Typing;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Diduny.Win.Native.Input;

// Port of: LayoutManager (orderedLayouts, getCurrentLayoutID, switchTo) and CharacterMapper.buildMap's OS part
// (Packages/PapugaKit/Sources/PapugaKit/Engine/). Spec 02 section 3.4, DECISIONS v4.
/// <summary>
/// The installed keyboard layouts (HKL), the layout of the window in front, the switch request and the character map
/// of each layout from ToUnicodeEx. A layout id is the HKL as 16 hex digits. Maps are cached per HKL.
/// </summary>
public static unsafe class KeyboardLayouts
{
    private const uint MapvkVscToVkEx = 3;
    private const byte KeyDown = 0x80;
    private const ushort SpaceScanCode = 0x39;

    /// <summary>Scan codes of the typing keys of a PC keyboard (row E to row B, the ISO key 0x56 and the ABNT/JIS keys).</summary>
    private static readonly ushort[] ScanCodes =
        [.. Range(0x02, 0x0D), .. Range(0x10, 0x1B), .. Range(0x1E, 0x29), .. Range(0x2B, 0x35), 0x39, 0x56, 0x73, 0x7D];

    private static readonly Dictionary<nint, KeyboardLayoutMap> Maps = [];
    private static readonly Lock MapsLock = new();

    public static string Id(nint hkl) => ((ulong)hkl).ToString("X16", CultureInfo.InvariantCulture);

    public static nint Handle(string id) => (nint)ulong.Parse(id, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>GetKeyboardLayoutList: the installed layouts in the system order.</summary>
    public static IReadOnlyList<string> Ordered()
    {
        var count = PInvoke.GetKeyboardLayoutList(0, null);
        if (count <= 0)
        {
            return [];
        }

        var list = new HKL[count];
        fixed (HKL* pointer = list)
        {
            count = PInvoke.GetKeyboardLayoutList(count, pointer);
        }

        return [.. list.Take(Math.Max(count, 0)).Select(h => Id((nint)h.Value))];
    }

    /// <summary>GetKeyboardLayout of the foreground window's thread.</summary>
    public static string Current()
    {
        var thread = PInvoke.GetWindowThreadProcessId(PInvoke.GetForegroundWindow(), null);
        return Id((nint)PInvoke.GetKeyboardLayout(thread).Value);
    }

    /// <summary>PostMessage(foreground, WM_INPUTLANGCHANGEREQUEST, 0, hkl).</summary>
    public static bool Request(string id)
    {
        var window = PInvoke.GetForegroundWindow();
        return !window.IsNull
            && PInvoke.PostMessage(window, PInvoke.WM_INPUTLANGCHANGEREQUEST, default, new LPARAM(Handle(id)));
    }

    /// <summary>The character map of a layout, built once (ToUnicodeEx per scan code × none, Shift, AltGr, Shift+AltGr).</summary>
    public static KeyboardLayoutMap Map(string id)
    {
        var hkl = Handle(id);
        lock (MapsLock)
        {
            if (!Maps.TryGetValue(hkl, out var map))
            {
                map = Build(hkl);
                Maps[hkl] = map;
            }

            return map;
        }
    }

    private static KeyboardLayoutMap Build(nint hkl) =>
        KeyboardLayoutMap.Build(
            ScanCodes,
            stroke => Type(hkl, stroke, clear: true),
            (dead, next) =>
            {
                // Dead key, then the next key; ToUnicodeEx keeps the dead state in between.
                if (Type(hkl, dead, clear: false) is not { IsDead: true })
                {
                    ClearDeadKey(hkl);
                    return null;
                }

                var output = Type(hkl, next, clear: true);
                return output is { IsDead: false, Text.Length: > 0 } ? output.Value.Text : null;
            });

    /// <summary>What <paramref name="stroke"/> types. With <paramref name="clear"/>, a dead key's state is cleared
    /// after the call (spec 02 section 3.4), so each probe starts clean.</summary>
    private static KeyOutput? Type(nint hkl, KeyStroke stroke, bool clear)
    {
        var vk = PInvoke.MapVirtualKeyEx(stroke.ScanCode, (MAP_VIRTUAL_KEY_TYPE)MapvkVscToVkEx, new HKL((void*)hkl));
        if (vk == 0)
        {
            return null;
        }

        var state = stackalloc byte[256];
        if (stroke.Shift)
        {
            state[VirtualKeys.Shift] = KeyDown;
        }

        if (stroke.AltGr)
        {
            state[VirtualKeys.Control] = KeyDown;
            state[VirtualKeys.Menu] = KeyDown;
        }

        var buffer = stackalloc char[8];
        var result = PInvoke.ToUnicodeEx(vk, stroke.ScanCode, state, buffer, 8, 0, new HKL((void*)hkl));
        if (result < 0)
        {
            var accent = new string(buffer, 0, 1);
            if (clear)
            {
                ClearDeadKey(hkl);
            }

            return new KeyOutput(accent, IsDead: true);
        }

        return result == 0 ? null : new KeyOutput(new string(buffer, 0, Math.Min(result, 8)));
    }

    /// <summary>Types a space until the dead-key state is gone.</summary>
    private static IEnumerable<ushort> Range(ushort first, ushort last) =>
        Enumerable.Range(first, last - first + 1).Select(code => (ushort)code);

    private static void ClearDeadKey(nint hkl)
    {
        var state = stackalloc byte[256];
        var buffer = stackalloc char[8];
        var vk = PInvoke.MapVirtualKeyEx(SpaceScanCode, (MAP_VIRTUAL_KEY_TYPE)MapvkVscToVkEx, new HKL((void*)hkl));
        for (var i = 0; i < 4 && PInvoke.ToUnicodeEx(vk, SpaceScanCode, state, buffer, 8, 0, new HKL((void*)hkl)) < 0; i++)
        {
        }
    }
}

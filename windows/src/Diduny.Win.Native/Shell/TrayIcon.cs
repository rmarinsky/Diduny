using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Controls;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Diduny.Win.Native.Shell;

/// <summary>One row of the tray menu. A null text is a separator. The text may hold "\t" + a shortcut hint.</summary>
public sealed record TrayMenuItem(uint Id, string? Text, bool Enabled = true)
{
    public static TrayMenuItem Separator { get; } = new(0, null);

    /// <summary>A submenu (MF_POPUP); the item itself sends no command.</summary>
    public IReadOnlyList<TrayMenuItem>? Children { get; init; }

    /// <summary>A radio item with its dot (MFT_RADIOCHECK + MFS_CHECKED).</summary>
    public bool Checked { get; init; }

    /// <summary>A section title ("Working on", "Processing"): Win32 menus have no headers, so a disabled row.</summary>
    public bool IsHeader { get; init; }

    public static TrayMenuItem Header(string text) => new(0, text, Enabled: false) { IsHeader = true };

    /// <summary>Bold text (MFS_DEFAULT; spec 12 section 5.2: the current meeting's row).</summary>
    public bool Bold { get; init; }

    /// <summary>
    /// The item paints itself (MFT_OWNERDRAW, spec 12 section 5.1). <see cref="Text"/> stays its accessible name
    /// (MSAAMENUINFO), so Narrator reads it.
    /// </summary>
    public ITrayOwnerDraw? OwnerDraw { get; init; }

    /// <summary>A Segoe Fluent Icons glyph in the bitmap column (HBMMENU_CALLBACK), drawn in the menu text color.</summary>
    public string? IconGlyph { get; init; }
}

/// <summary>A size in physical pixels.</summary>
public readonly record struct TraySize(int Width, int Height);

/// <summary>A rectangle in physical pixels of the menu's device context.</summary>
public readonly record struct TrayRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;
}

/// <summary>
/// An owner-drawn tray menu item (spec 12 section 5.1). The tray paints the menu background and the hot state first;
/// <see cref="Draw"/> paints the content. <c>dpi</c> is the DPI of the monitor that shows the menu.
/// </summary>
public interface ITrayOwnerDraw
{
    TraySize Measure(uint dpi);

    void Draw(nint hdc, TrayRect rect, uint dpi, bool isDarkMenu);
}

/// <summary>What <c>GetMenuItemInfo</c> reads back from a built menu (tests).</summary>
internal sealed record TrayMenuItemInfo(uint Id, uint Type, uint State, IReadOnlyList<TrayMenuItemInfo>? Children, string? AccessibleName = null);

/// <summary>
/// The tray icon (spec 05 section 2): Shell_NotifyIcon with NOTIFYICON_VERSION_4 and NIF_SHOWTIP, a Win32 popup
/// menu built again each time it opens, left click / Enter (NIN_SELECT, NIN_KEYSELECT) and right click / Shift+F10
/// (WM_CONTEXTMENU). Re-adds itself when Explorer restarts (TaskbarCreated). Create it on the UI thread.
/// </summary>
public sealed unsafe class TrayIcon : IDisposable
{
    private const string ClassName = "DidunyTray";
    private const uint CallbackMessage = PInvoke.WM_APP + 10;

    /// <summary>NIN_KEYSELECT = NIN_SELECT | NINF_KEY.</summary>
    private const uint NinKeySelect = PInvoke.NIN_SELECT | 0x1;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_BOTTOMALIGN = 0x0020;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint MsaaMenuSignature = 0xAA0DF00D;
    private const uint OdtMenu = 1;
    private const uint OdsSelected = 0x0001;
    private const uint OdsGrayed = 0x0002;
    private const uint OdsDisabled = 0x0004;
    private const int MenuPopupBackground = 9;
    private const int MenuPopupItem = 14;
    private const int MenuItemHot = 2;
    private static readonly WNDPROC WndProcDelegate = StaticWndProc;
    private static TrayIcon? instance;
    private static MenuBuild? openMenu;

    private readonly uint taskbarCreated;
    private readonly Guid id;
    private HWND hwnd;
    private HICON icon;
    private string tooltip = "Diduny";
    private bool added;

    /// <param name="id">A stable GUID for the icon, so Windows keeps the user's pin choice (one per channel).</param>
    public TrayIcon(Guid id)
    {
        this.id = id;
        instance = this;
        fixed (char* name = ClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = WndProcDelegate,
                hInstance = (HINSTANCE)PInvoke.GetModuleHandle((string?)null).DangerousGetHandle(),
                lpszClassName = name,
            };
            PInvoke.RegisterClassEx(wc);
        }

        hwnd = PInvoke.CreateWindowEx(0, ClassName, "Diduny tray", 0, 0, 0, 0, 0, HWND.Null, null, null, null);
        taskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");
    }

    /// <summary>Left click, double click or Enter on the icon. Fires once per click (spec 05 section 2.2).</summary>
    public event Action? Selected;

    /// <summary>A menu item was chosen.</summary>
    public event Action<uint>? Command;

    /// <summary>Builds the menu again each time it opens (Mac menuNeedsUpdate).</summary>
    public Func<IReadOnlyList<TrayMenuItem>>? BuildMenu { get; set; }

    /// <summary>Load an .ico file at the small-icon size for the system DPI and show it with the tooltip.</summary>
    public void SetIcon(string icoPath, string tooltipText)
    {
        var dpi = PInvoke.GetDpiForSystem();
        var cx = PInvoke.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CXSMICON, dpi);
        HANDLE handle;
        fixed (char* path = icoPath)
        {
            handle = PInvoke.LoadImage(HINSTANCE.Null, path, GDI_IMAGE_TYPE.IMAGE_ICON, cx, cx, IMAGE_FLAGS.LR_LOADFROMFILE);
        }

        if (!icon.IsNull)
        {
            PInvoke.DestroyIcon(icon);
        }

        icon = new HICON(handle.Value);
        // Tooltip max 127 characters.
        tooltip = tooltipText.Length > 127 ? tooltipText[..127] : tooltipText;
        Update();
    }

    private void Update()
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = hwnd,
            uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP
                | NOTIFY_ICON_DATA_FLAGS.NIF_SHOWTIP | NOTIFY_ICON_DATA_FLAGS.NIF_GUID,
            uCallbackMessage = CallbackMessage,
            hIcon = icon,
            guidItem = id,
        };
        data.szTip = tooltip;

        if (!added)
        {
            if (!PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, &data))
            {
                // A stale icon with this GUID from a crashed run: remove it and add again.
                PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, &data);
                if (!PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, &data))
                {
                    Log.Ui.Error($"tray icon add failed");
                    return;
                }
            }

            data.Anonymous.uVersion = PInvoke.NOTIFYICON_VERSION_4;
            PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_SETVERSION, &data);
            added = true;
            return;
        }

        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, &data);
    }

    private static LRESULT StaticWndProc(HWND h, uint msg, WPARAM wParam, LPARAM lParam) =>
        instance is { } tray && h == tray.hwnd ? tray.WndProc(h, msg, wParam, lParam) : PInvoke.DefWindowProc(h, msg, wParam, lParam);

    private LRESULT WndProc(HWND h, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == taskbarCreated)
        {
            added = false;
            Update();
            return default;
        }

        if (msg == PInvoke.WM_MEASUREITEM && openMenu is { } measuring)
        {
            var measure = (MEASUREITEMSTRUCT*)lParam.Value;
            if ((uint)measure->CtlType == OdtMenu && measuring.Find((nint)measure->itemData) is { } entry)
            {
                var size = entry.OwnerDraw?.Measure(measuring.Dpi) ?? GlyphSize(measuring.Dpi);
                measure->itemWidth = (uint)size.Width;
                measure->itemHeight = (uint)size.Height;
                return new LRESULT(1);
            }
        }

        if (msg == PInvoke.WM_DRAWITEM && openMenu is { } drawing)
        {
            var draw = (DRAWITEMSTRUCT*)lParam.Value;
            if ((uint)draw->CtlType == OdtMenu && drawing.Find((nint)draw->itemData) is { } entry)
            {
                DrawEntry(h, draw, entry, drawing.Dpi);
                return new LRESULT(1);
            }
        }

        if (msg == CallbackMessage)
        {
            var ev = (uint)(lParam.Value & 0xFFFF);
            switch (ev)
            {
                case PInvoke.NIN_SELECT:
                case NinKeySelect:
                    Selected?.Invoke();
                    break;
                case PInvoke.WM_CONTEXTMENU:
                    ShowMenu((short)(wParam.Value & 0xFFFF), (short)((wParam.Value >> 16) & 0xFFFF));
                    break;
            }

            return default;
        }

        return PInvoke.DefWindowProc(h, msg, wParam, lParam);
    }

    private void ShowMenu(int x, int y)
    {
        using var build = new MenuBuild(MonitorDpi(x, y));
        var menu = CreateMenu(BuildMenu?.Invoke() ?? [], build);
        openMenu = build;
        try
        {
            // So the menu closes on an outside click (spec 05 section 2.2 note).
            PInvoke.SetForegroundWindow(hwnd);
            var chosen = PInvoke.TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, x, y, hwnd, (TPMPARAMS*)null);
            PInvoke.DestroyMenu(menu);
            if (chosen.Value != 0)
            {
                Command?.Invoke((uint)chosen.Value);
            }
        }
        finally
        {
            openMenu = null;
        }
    }

    private static uint MonitorDpi(int x, int y)
    {
        var monitor = PInvoke.MonitorFromPoint(new System.Drawing.Point(x, y), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        return PInvoke.GetDpiForMonitor(monitor, Windows.Win32.UI.HiDpi.MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpiX, out _).Succeeded
            ? dpiX
            : PInvoke.GetDpiForSystem();
    }

    private static TraySize GlyphSize(uint dpi)
    {
        var side = (int)Math.Round(16.0 * dpi / 96);
        return new(side, side);
    }

    /// <summary>The menu text color is light on a dark (high-contrast) menu. Tray menus are light otherwise.</summary>
    private static bool IsDarkMenu()
    {
        var text = PInvoke.GetSysColor(SYS_COLOR_INDEX.COLOR_MENUTEXT);
        var luminance = ((0.299 * (text & 0xFF)) + (0.587 * ((text >> 8) & 0xFF)) + (0.114 * ((text >> 16) & 0xFF))) / 255;
        return luminance > 0.5;
    }

    private static void DrawEntry(HWND window, DRAWITEMSTRUCT* draw, MenuEntry entry, uint dpi)
    {
        var hdc = draw->hDC;
        var rect = draw->rcItem;
        var state = (uint)draw->itemState;
        var disabled = (state & (OdsDisabled | OdsGrayed)) != 0;
        var selected = (state & OdsSelected) != 0;
        if (entry.OwnerDraw is { } owner)
        {
            // The system leaves the whole item to the owner: the themed menu background, then the hot state.
            using var theme = PInvoke.OpenThemeDataForDpi(window, "MENU", dpi);
            if (!theme.IsInvalid)
            {
                var handle = (HTHEME)theme.DangerousGetHandle();
                PInvoke.DrawThemeBackground(handle, hdc, MenuPopupBackground, 0, &rect, null);
                if (selected && !disabled)
                {
                    PInvoke.DrawThemeBackground(handle, hdc, MenuPopupItem, MenuItemHot, &rect, null);
                }
            }
            else
            {
                var brush = PInvoke.GetSysColorBrush(selected && !disabled ? SYS_COLOR_INDEX.COLOR_MENUHILIGHT : SYS_COLOR_INDEX.COLOR_MENU);
                _ = PInvoke.FillRect(hdc, &rect, brush);
            }

            owner.Draw((nint)hdc.Value, new TrayRect(rect.left, rect.top, rect.right, rect.bottom), dpi, IsDarkMenu());
            return;
        }

        if (entry.Glyph is { } glyph)
        {
            DrawGlyph(hdc, rect, glyph, dpi, disabled);
        }
    }

    /// <summary>One Segoe Fluent Icons glyph (Segoe MDL2 Assets on Windows 10), centred in the bitmap column.</summary>
    private static void DrawGlyph(HDC hdc, RECT rect, string glyph, uint dpi, bool disabled)
    {
        var font = new LOGFONTW
        {
            lfHeight = -(int)Math.Round(14.0 * dpi / 96),
            lfWeight = 400,
            lfCharSet = FONT_CHARSET.DEFAULT_CHARSET,
            lfQuality = FONT_QUALITY.CLEARTYPE_QUALITY,
        };
        font.lfFaceName = Environment.OSVersion.Version.Build >= 22000 ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        using var handle = PInvoke.CreateFontIndirect(font);
        var old = PInvoke.SelectObject(hdc, (HGDIOBJ)handle.DangerousGetHandle());
        PInvoke.SetBkMode(hdc, BACKGROUND_MODE.TRANSPARENT);
        PInvoke.SetTextColor(hdc, new COLORREF(PInvoke.GetSysColor(disabled ? SYS_COLOR_INDEX.COLOR_GRAYTEXT : SYS_COLOR_INDEX.COLOR_MENUTEXT)));
        fixed (char* text = glyph)
        {
            _ = PInvoke.DrawText(hdc, text, glyph.Length, &rect, DRAW_TEXT_FORMAT.DT_CENTER | DRAW_TEXT_FORMAT.DT_VCENTER | DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_NOPREFIX);
        }

        PInvoke.SelectObject(hdc, old);
    }

    /// <summary>A popup menu with its submenus. DestroyMenu on the root destroys the submenus too.</summary>
    internal static HMENU CreateMenu(IReadOnlyList<TrayMenuItem> items, MenuBuild build)
    {
        var menu = PInvoke.CreatePopupMenu();
        uint position = 0;
        foreach (var item in items)
        {
            var info = new MENUITEMINFOW { cbSize = (uint)sizeof(MENUITEMINFOW) };
            if (item.Text is null)
            {
                info.fMask = MENU_ITEM_MASK.MIIM_FTYPE;
                info.fType = MENU_ITEM_TYPE.MFT_SEPARATOR;
                PInvoke.InsertMenuItem(menu, position++, true, &info);
                continue;
            }

            info.fMask = MENU_ITEM_MASK.MIIM_FTYPE | MENU_ITEM_MASK.MIIM_ID | MENU_ITEM_MASK.MIIM_STATE;
            info.fType = item.Checked ? MENU_ITEM_TYPE.MFT_RADIOCHECK : 0;
            info.fState = (item.Enabled && !item.IsHeader ? MENU_ITEM_STATE.MFS_ENABLED : MENU_ITEM_STATE.MFS_DISABLED)
                | (item.Checked ? MENU_ITEM_STATE.MFS_CHECKED : 0)
                | (item.Bold ? MENU_ITEM_STATE.MFS_DEFAULT : 0);
            info.wID = item.IsHeader || item.Children is not null ? 0 : item.Id;
            if (item.Children is { } children)
            {
                info.fMask |= MENU_ITEM_MASK.MIIM_SUBMENU;
                info.hSubMenu = CreateMenu(children, build);
            }

            if (item.OwnerDraw is not null || item.IconGlyph is not null)
            {
                // The item data points to MSAAMENUINFO, so screen readers get the text of an owner-drawn item.
                info.fMask |= MENU_ITEM_MASK.MIIM_DATA;
                info.dwItemData = (nuint)build.Add(item.Text, new MenuEntry(item.OwnerDraw, item.IconGlyph));
            }

            if (item.OwnerDraw is not null)
            {
                info.fType |= MENU_ITEM_TYPE.MFT_OWNERDRAW;
                PInvoke.InsertMenuItem(menu, position++, true, &info);
                continue;
            }

            if (item.IconGlyph is not null)
            {
                info.fMask |= MENU_ITEM_MASK.MIIM_BITMAP;
                info.hbmpItem = new HBITMAP(-1); // HBMMENU_CALLBACK
            }

            info.fMask |= MENU_ITEM_MASK.MIIM_STRING;
            fixed (char* text = item.Text)
            {
                info.dwTypeData = text;
                PInvoke.InsertMenuItem(menu, position++, true, &info);
            }
        }

        return menu;
    }

    /// <summary>Builds the menu, reads every item back with GetMenuItemInfo and destroys it (tests).</summary>
    internal static IReadOnlyList<TrayMenuItemInfo> Inspect(IReadOnlyList<TrayMenuItem> items)
    {
        using var build = new MenuBuild(96);
        var menu = CreateMenu(items, build);
        try
        {
            return Read(menu);
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }

        static IReadOnlyList<TrayMenuItemInfo> Read(HMENU menu)
        {
            var count = PInvoke.GetMenuItemCount(menu);
            var result = new List<TrayMenuItemInfo>();
            for (uint i = 0; i < count; i++)
            {
                var info = new MENUITEMINFOW
                {
                    cbSize = (uint)sizeof(MENUITEMINFOW),
                    fMask = MENU_ITEM_MASK.MIIM_FTYPE | MENU_ITEM_MASK.MIIM_STATE | MENU_ITEM_MASK.MIIM_ID | MENU_ITEM_MASK.MIIM_SUBMENU | MENU_ITEM_MASK.MIIM_DATA,
                };
                PInvoke.GetMenuItemInfo(menu, i, true, &info);
                var name = MenuBuild.AccessibleName((nint)info.dwItemData);
                result.Add(new TrayMenuItemInfo(info.wID, (uint)info.fType, (uint)info.fState, info.hSubMenu.IsNull ? null : Read(info.hSubMenu), name));
            }

            return result;
        }
    }

    public void Dispose()
    {
        if (added)
        {
            var data = new NOTIFYICONDATAW { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = hwnd, uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_GUID, guidItem = id };
            PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, &data);
            added = false;
        }

        if (!icon.IsNull)
        {
            PInvoke.DestroyIcon(icon);
        }

        if (hwnd != HWND.Null)
        {
            PInvoke.DestroyWindow(hwnd);
            hwnd = HWND.Null;
        }
    }

    /// <summary>What an item with item data paints: its owner draw, or its glyph.</summary>
    internal sealed record MenuEntry(ITrayOwnerDraw? OwnerDraw, string? Glyph);

    /// <summary>
    /// The item data of one menu build: an unmanaged MSAAMENUINFO block per owner-drawn or glyph item (its text follows
    /// the struct), freed after the menu closes. Command ids stay the items' own ids.
    /// </summary>
    internal sealed class MenuBuild(uint dpi) : IDisposable
    {
        private readonly Dictionary<nint, MenuEntry> entries = [];

        public uint Dpi { get; } = dpi;

        public nint Add(string? text, MenuEntry entry)
        {
            var value = text ?? string.Empty;
            var block = (nint)NativeMemory.AllocZeroed((nuint)(sizeof(MsaaMenuInfo) + ((value.Length + 1) * sizeof(char))));
            var info = (MsaaMenuInfo*)block;
            var chars = (char*)(info + 1);
            value.AsSpan().CopyTo(new Span<char>(chars, value.Length));
            info->Signature = MsaaMenuSignature;
            info->Length = (uint)value.Length;
            info->Text = chars;
            entries[block] = entry;
            return block;
        }

        public MenuEntry? Find(nint data) => entries.GetValueOrDefault(data);

        /// <summary>The text of an MSAAMENUINFO block, or null for other item data.</summary>
        public static string? AccessibleName(nint data)
        {
            if (data == 0)
            {
                return null;
            }

            var info = (MsaaMenuInfo*)data;
            return info->Signature == MsaaMenuSignature ? new string(info->Text, 0, (int)info->Length) : null;
        }

        public void Dispose()
        {
            foreach (var block in entries.Keys)
            {
                NativeMemory.Free((void*)block);
            }

            entries.Clear();
        }
    }

    /// <summary>MSAAMENUINFO (oleacc.h): MSAA reads an owner-drawn menu item's name from it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MsaaMenuInfo
    {
        public uint Signature;
        public uint Length;
        public char* Text;
    }
}

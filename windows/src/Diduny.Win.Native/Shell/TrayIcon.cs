using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Windows.Win32;
using Windows.Win32.Foundation;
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
}

/// <summary>What <c>GetMenuItemInfo</c> reads back from a built menu (tests).</summary>
internal sealed record TrayMenuItemInfo(uint Id, uint Type, uint State, IReadOnlyList<TrayMenuItemInfo>? Children);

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
    private static readonly WNDPROC WndProcDelegate = StaticWndProc;
    private static TrayIcon? instance;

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
        var menu = CreateMenu(BuildMenu?.Invoke() ?? []);

        // So the menu closes on an outside click (spec 05 section 2.2 note).
        PInvoke.SetForegroundWindow(hwnd);
        var chosen = PInvoke.TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, x, y, hwnd, (TPMPARAMS*)null);
        PInvoke.DestroyMenu(menu);
        if (chosen.Value != 0)
        {
            Command?.Invoke((uint)chosen.Value);
        }
    }

    /// <summary>A popup menu with its submenus. DestroyMenu on the root destroys the submenus too.</summary>
    internal static HMENU CreateMenu(IReadOnlyList<TrayMenuItem> items)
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

            info.fMask = MENU_ITEM_MASK.MIIM_FTYPE | MENU_ITEM_MASK.MIIM_STRING | MENU_ITEM_MASK.MIIM_ID | MENU_ITEM_MASK.MIIM_STATE;
            info.fType = MENU_ITEM_TYPE.MFT_STRING | (item.Checked ? MENU_ITEM_TYPE.MFT_RADIOCHECK : 0);
            info.fState = (item.Enabled && !item.IsHeader ? MENU_ITEM_STATE.MFS_ENABLED : MENU_ITEM_STATE.MFS_DISABLED)
                | (item.Checked ? MENU_ITEM_STATE.MFS_CHECKED : 0);
            info.wID = item.IsHeader || item.Children is not null ? 0 : item.Id;
            if (item.Children is { } children)
            {
                info.fMask |= MENU_ITEM_MASK.MIIM_SUBMENU;
                info.hSubMenu = CreateMenu(children);
            }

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
        var menu = CreateMenu(items);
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
                    fMask = MENU_ITEM_MASK.MIIM_FTYPE | MENU_ITEM_MASK.MIIM_STATE | MENU_ITEM_MASK.MIIM_ID | MENU_ITEM_MASK.MIIM_SUBMENU,
                };
                PInvoke.GetMenuItemInfo(menu, i, true, &info);
                result.Add(new TrayMenuItemInfo(info.wID, (uint)info.fType, (uint)info.fState, info.hSubMenu.IsNull ? null : Read(info.hSubMenu)));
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
}

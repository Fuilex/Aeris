using System.Runtime.InteropServices;
using Aeris.Core.Models;

namespace Aeris.Windows.Services;

public sealed record TrayAnchorRect(int Left, int Top, int Right, int Bottom);

public sealed record TrayMenuModel(
    string DeviceName,
    string BatterySummary,
    bool IsConnected,
    IReadOnlyList<ListeningMode> AvailableModes,
    ListeningMode? ActiveMode,
    bool CanControlModes,
    string Language,
    IReadOnlyList<KnownPairSummary>? KnownPairs = null,
    string? ActivePairAddress = null);

/// <summary>
/// Native Win32 Shell_NotifyIconW system tray icon with zero WinForms/third-party dependency.
/// Supports dynamic model icons, hover tooltips, Shell_NotifyIconGetRect anchoring, and native context menus.
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    public const int CallbackMessage = 0x8001; // WM_APP + 1

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIM_SETVERSION = 0x00000004;
    private const uint NOTIFYICON_VERSION_4 = 4;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int NIN_SELECT = 0x0400;
    private const int NIN_KEYSELECT = 0x0401;

    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint MF_GRAYED = 0x00000001;
    private const uint MF_DISABLED = 0x00000002;
    private const uint MF_CHECKED = 0x00000008;
    private const uint MF_POPUP = 0x00000010;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_BOTTOMALIGN = 0x0020;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x0010;
    private const uint LR_DEFAULTSIZE = 0x0040;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public Guid guidItem;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT iconLocation);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    private IntPtr _hwnd;
    private IntPtr _currentIcon;
    private string? _currentIconPath;
    private bool _added;
    private long _lastLeftClickTick;
    private long _lastRightClickTick;
    private const uint TrayIconId = 1;

    public event EventHandler? LeftClicked;
    public event EventHandler<TrayAnchorRect?>? RightClicked;
    public event EventHandler<ListeningMode>? ModeSelected;
    public event EventHandler? ConnectToggleRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? ExitRequested;

    public Func<TrayMenuModel>? MenuModelProvider { get; set; }

    public void Initialize(IntPtr hwnd, string? iconPath, string tooltip)
    {
        _hwnd = hwnd;
        LoadIconFromFile(iconPath);

        var nid = CreateBaseData(NIF_MESSAGE | NIF_ICON | NIF_TIP, tooltip);
        _added = Shell_NotifyIconW(NIM_ADD, ref nid);
        if (_added)
        {
            nid.uVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIconW(NIM_SETVERSION, ref nid);
        }
    }

    public void Update(string? iconPath, string tooltip)
    {
        if (!_added) return;
        uint flags = NIF_TIP;
        if (!string.Equals(iconPath, _currentIconPath, StringComparison.OrdinalIgnoreCase))
        {
            LoadIconFromFile(iconPath);
            flags |= NIF_ICON;
        }
        var nid = CreateBaseData(flags, tooltip);
        Shell_NotifyIconW(NIM_MODIFY, ref nid);
    }

    public TrayAnchorRect? GetIconRect()
    {
        if (!_added || _hwnd == IntPtr.Zero) return null;
        var id = new NOTIFYICONIDENTIFIER
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
            hWnd = _hwnd,
            uID = TrayIconId
        };
        if (Shell_NotifyIconGetRect(ref id, out var rc) == 0 && rc.Right > rc.Left && rc.Bottom > rc.Top)
            return new TrayAnchorRect(rc.Left, rc.Top, rc.Right, rc.Bottom);
        return null;
    }

    public bool HandleWindowMessage(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != CallbackMessage) return false;

        int eventId = lParam.ToInt32() & 0xFFFF;
        long now = Environment.TickCount64;
        switch (eventId)
        {
            case WM_LBUTTONUP:
            case WM_LBUTTONDBLCLK:
            case NIN_SELECT:
            case NIN_KEYSELECT:
                // NOTIFYICON_VERSION_4 can emit both WM_LBUTTONUP and NIN_SELECT for one click
                if (now - _lastLeftClickTick < 180)
                    return true;
                _lastLeftClickTick = now;
                LeftClicked?.Invoke(this, EventArgs.Empty);
                return true;

            case WM_RBUTTONUP:
            case WM_CONTEXTMENU:
                if (now - _lastRightClickTick < 180)
                    return true;
                _lastRightClickTick = now;
                if (RightClicked is not null)
                    RightClicked.Invoke(this, GetIconRect());
                else
                    ShowContextMenu();
                return true;
        }
        return false;
    }

    private void ShowContextMenu()
    {
        var model = MenuModelProvider?.Invoke();
        bool en = model?.Language == "en";

        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            string title = model?.DeviceName ?? "Aeris";
            AppendMenuW(menu, MF_STRING | MF_GRAYED | MF_DISABLED, UIntPtr.Zero, title);

            if (!string.IsNullOrWhiteSpace(model?.BatterySummary))
                AppendMenuW(menu, MF_STRING | MF_GRAYED | MF_DISABLED, UIntPtr.Zero, model.BatterySummary);

            AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);

            // Listening modes submenu when supported & connected
            if (model is { IsConnected: true, AvailableModes.Count: > 0 })
            {
                IntPtr sub = CreatePopupMenu();
                foreach (var mode in model.AvailableModes)
                {
                    uint flags = MF_STRING;
                    if (model.ActiveMode == mode) flags |= MF_CHECKED;
                    if (!model.CanControlModes) flags |= MF_GRAYED;
                    AppendMenuW(sub, flags, (UIntPtr)(100 + (int)mode), GetModeLabel(mode, en));
                }
                AppendMenuW(menu, MF_POPUP, (UIntPtr)(ulong)sub.ToInt64(), en ? "Listening Mode" : "Режим прослушивания");
                AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            }

            string connectLabel = model?.IsConnected == true
                ? (en ? "Bluetooth Settings…" : "Настройки Bluetooth…")
                : (en ? "Connect" : "Подключить");
            AppendMenuW(menu, MF_STRING, (UIntPtr)201, connectLabel);
            AppendMenuW(menu, MF_STRING, (UIntPtr)202, en ? "Settings…" : "Настройки…");
            AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenuW(menu, MF_STRING, (UIntPtr)299, en ? "Quit Aeris" : "Выйти");

            GetCursorPos(out var pt);
            SetForegroundWindow(_hwnd);
            uint cmd = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_BOTTOMALIGN, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);

            switch (cmd)
            {
                case 101: ModeSelected?.Invoke(this, ListeningMode.Off); break;
                case 102: ModeSelected?.Invoke(this, ListeningMode.NoiseCancellation); break;
                case 103: ModeSelected?.Invoke(this, ListeningMode.Transparency); break;
                case 104: ModeSelected?.Invoke(this, ListeningMode.Adaptive); break;
                case 201: ConnectToggleRequested?.Invoke(this, EventArgs.Empty); break;
                case 202: SettingsRequested?.Invoke(this, EventArgs.Empty); break;
                case 299: ExitRequested?.Invoke(this, EventArgs.Empty); break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static string GetModeLabel(ListeningMode mode, bool en) => (mode, en) switch
    {
        (ListeningMode.Off, true) => "Off",
        (ListeningMode.Transparency, true) => "Transparency",
        (ListeningMode.Adaptive, true) => "Adaptive",
        (ListeningMode.NoiseCancellation, true) => "Noise Cancellation",
        (ListeningMode.Off, false) => "Выкл.",
        (ListeningMode.Transparency, false) => "Прозрачность",
        (ListeningMode.Adaptive, false) => "Адаптивный",
        (ListeningMode.NoiseCancellation, false) => "Шумоподавление",
        _ => mode.ToString()
    };

    private NOTIFYICONDATAW CreateBaseData(uint flags, string tooltip)
    {
        string safeTip = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        return new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = flags,
            uCallbackMessage = CallbackMessage,
            hIcon = _currentIcon,
            szTip = safeTip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };
    }

    private void LoadIconFromFile(string? path)
    {
        IntPtr newIcon = IntPtr.Zero;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            newIcon = LoadImageW(IntPtr.Zero, path, IMAGE_ICON, 32, 32, LR_LOADFROMFILE);
        }
        if (newIcon != IntPtr.Zero)
        {
            if (_currentIcon != IntPtr.Zero)
                DestroyIcon(_currentIcon);
            _currentIcon = newIcon;
            _currentIconPath = path;
        }
    }

    public void Dispose()
    {
        if (_added)
        {
            var nid = CreateBaseData(0, string.Empty);
            Shell_NotifyIconW(NIM_DELETE, ref nid);
            _added = false;
        }
        if (_currentIcon != IntPtr.Zero)
        {
            DestroyIcon(_currentIcon);
            _currentIcon = IntPtr.Zero;
        }
    }
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Aeris.Windows.Services;

namespace Aeris.App.Interop;

public static class WindowBackdropHelper
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWA_CLOAK = 13;

    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Desktop Acrylic!

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth, cxRightWidth, cyTopHeight, cyBottomHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    private const uint WM_CLOSE = 0x0010;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    private static readonly Dictionary<IntPtr, (bool IsDark, bool EnableAcrylic)> BackdropCache = new();

    public static void ApplyWindows11Acrylic(Window window, bool isDark, bool enableAcrylic)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        if (BackdropCache.TryGetValue(hwnd, out var prev) && prev.IsDark == isDark && prev.EnableAcrylic == enableAcrylic)
            return;
        BackdropCache[hwnd] = (isDark, enableAcrylic);

        // Keep WPF HwndSource background fully transparent so real DWM Acrylic shows through
        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
        {
            target.BackgroundColor = Colors.Transparent;
        }

        // Extend glass frame into entire client area
        var margins = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);

        // Native Windows 11 rounded corners + delicate glass rim border color (0x00BBGGRR)
        int cornerPref = DWMWCP_ROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

        int borderColor = isDark ? 0x0044403C : 0x00DFD8D5;
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));

        // Dark/light window chrome hint
        int dark = isDark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        // Real Desktop Acrylic (DWMSBT_TRANSIENTWINDOW) or opaque fallback
        int backdrop = enableAcrylic ? DWMSBT_TRANSIENTWINDOW : DWMSBT_NONE;
        DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
    }

    public static void SetCloaked(Window window, bool cloaked)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        int val = cloaked ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref val, sizeof(int));
    }

    public static void DismissTrayOverflowAndActivate(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Close Windows 11 NotifyIconOverflowWindow if it is currently open over the tray
        IntPtr overflow = FindWindowW("TopLevelWindowForOverflowXamlIsland", null);
        if (overflow == IntPtr.Zero)
            overflow = FindWindowW("NotifyIconOverflowWindow", null);
        if (overflow != IntPtr.Zero)
            PostMessageW(overflow, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

        SetForegroundWindow(hwnd);
        BringWindowToTop(hwnd);
    }

    public static void PositionMenuAtCursor(Window menuWindow, double marginDip = 10)
    {
        IntPtr hwnd = new WindowInteropHelper(menuWindow).Handle;
        if (hwnd == IntPtr.Zero) return;

        GetCursorPos(out POINT pt);
        double dpiScale = GetWindowDpiScale(hwnd);
        double wDip = menuWindow.ActualWidth > 10 ? menuWindow.ActualWidth : menuWindow.Width;
        double hDip = menuWindow.ActualHeight > 10 ? menuWindow.ActualHeight : menuWindow.Height;
        int winW = (int)Math.Round(wDip * dpiScale);
        int winH = (int)Math.Round(hDip * dpiScale);
        int marginPx = (int)Math.Round(marginDip * dpiScale);

        IntPtr hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(hMon, ref mi))
            return;

        var work = mi.rcWork;
        // Open cleanly upward & slightly left of cursor (macOS/Win11 tray menu feel), clamped inside work area
        int x = pt.X - winW + (int)Math.Round(24 * dpiScale);
        int y = pt.Y - winH - (int)Math.Round(8 * dpiScale);

        if (y < work.Top + marginPx)
            y = pt.Y + (int)Math.Round(8 * dpiScale);

        x = Math.Clamp(x, work.Left + marginPx, Math.Max(work.Left + marginPx, work.Right - winW - marginPx));
        y = Math.Clamp(y, work.Top + marginPx, Math.Max(work.Top + marginPx, work.Bottom - winH - marginPx));

        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public static void PositionAnchoredToTray(Window window, TrayAnchorRect? anchorRect, double marginDip = 12)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        double dpiScale = GetWindowDpiScale(hwnd);
        int winW = (int)Math.Round(window.Width * dpiScale);
        int winH = (int)Math.Round(window.ActualHeight > 1 ? window.ActualHeight * dpiScale : window.Height * dpiScale);
        int marginPx = (int)Math.Round(marginDip * dpiScale);

        POINT refPt = anchorRect is not null
            ? new POINT { X = (anchorRect.Left + anchorRect.Right) / 2, Y = (anchorRect.Top + anchorRect.Bottom) / 2 }
            : new POINT { X = (int)SystemParameters.WorkArea.Right, Y = (int)SystemParameters.WorkArea.Bottom };

        IntPtr hMon = MonitorFromPoint(refPt, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(hMon, ref mi))
        {
            var wa = SystemParameters.WorkArea;
            window.Left = wa.Right - window.Width - marginDip;
            window.Top = wa.Bottom - window.Height - marginDip;
            return;
        }

        var work = mi.rcWork;
        int targetX;
        int targetY;

        // If the icon is inside the Windows 11 overflow flyout (above the taskbar, not on it),
        // anchor cleanly flush to the bottom-right corner like Windows 11 Quick Settings.
        bool isInsideOverflowFlyout = anchorRect is not null
            && anchorRect.Bottom < work.Bottom - (int)(16 * dpiScale)
            && anchorRect.Top > work.Top + (int)(60 * dpiScale);

        if (anchorRect is not null && !isInsideOverflowFlyout)
        {
            targetX = ((anchorRect.Left + anchorRect.Right) / 2) - (winW / 2);
            if (anchorRect.Top >= work.Bottom - (int)(120 * dpiScale))
                targetY = work.Bottom - winH - marginPx;
            else if (anchorRect.Bottom <= work.Top + (int)(120 * dpiScale))
                targetY = work.Top + marginPx;
            else
                targetY = work.Bottom - winH - marginPx;
        }
        else
        {
            targetX = work.Right - winW - marginPx;
            targetY = work.Bottom - winH - marginPx;
        }

        targetX = Math.Clamp(targetX, work.Left + marginPx, Math.Max(work.Left + marginPx, work.Right - winW - marginPx));
        targetY = Math.Clamp(targetY, work.Top + marginPx, Math.Max(work.Top + marginPx, work.Bottom - winH - marginPx));

        SetWindowPos(hwnd, IntPtr.Zero, targetX, targetY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public static void ClearBackdropCache(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero) BackdropCache.Remove(hwnd);
    }

    public static (int TargetX, int TargetY, int OffscreenX) GetBottomRightSlideCoords(Window window, double marginDip = 18)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        var wa = SystemParameters.WorkArea;
        double dpiScale = hwnd != IntPtr.Zero ? GetWindowDpiScale(hwnd) : 1.0;
        int winW = (int)Math.Round(window.Width * dpiScale);
        int winH = (int)Math.Round(window.Height * dpiScale);
        int marginPx = (int)Math.Round(marginDip * dpiScale);

        POINT pt = new() { X = (int)(wa.Right * dpiScale) - 10, Y = (int)(wa.Bottom * dpiScale) - 10 };
        IntPtr hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (GetMonitorInfoW(hMon, ref mi))
        {
            int targetX = mi.rcWork.Right - winW - marginPx;
            int targetY = mi.rcWork.Bottom - winH - marginPx;
            int offscreenX = mi.rcWork.Right + marginPx;
            return (targetX, targetY, offscreenX);
        }

        int fallbackX = (int)Math.Round((wa.Right - window.Width - marginDip) * dpiScale);
        int fallbackY = (int)Math.Round((wa.Bottom - window.Height - marginDip) * dpiScale);
        int fallbackOff = (int)Math.Round((wa.Right + marginDip) * dpiScale);
        return (fallbackX, fallbackY, fallbackOff);
    }

    public static void MoveWindowPixels(Window window, int xPx, int yPx)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, IntPtr.Zero, xPx, yPx, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public static void PositionBottomRightOnPrimary(Window window, double marginDip = 16)
    {
        var (x, y, _) = GetBottomRightSlideCoords(window, marginDip);
        MoveWindowPixels(window, x, y);
    }

    public static double GetWindowDpiScale(IntPtr hwnd)
    {
        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi > 0) return dpi / 96.0;
        }
        catch { }
        return 1.0;
    }
}

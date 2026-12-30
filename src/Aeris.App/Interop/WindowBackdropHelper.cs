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

    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWCP_ROUND = 2;
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Desktop Acrylic (tinted)

    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_DISABLED = 0;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct ACCENT_POLICY
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor; // 0xAABBGGRR (AA must be >= 0x06 or DWM turns opaque!)
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWCOMPOSITIONATTRIBDATA
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect, int nWidthEllipse, int nHeightEllipse);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private const uint WM_CLOSE = 0x0010;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    private static readonly Dictionary<IntPtr, (bool IsDark, bool EnableAcrylic, bool IsClear, byte AccentAlpha, bool IsMacOs)> BackdropCache = new();

    /// <summary>
    /// Applies a DPI-accurate macOS Tahoe super-rounded window clip region (22 DIP) when macOS mode
    /// is active (physically cutting off DWM's 8px corner backdrop/shadow so zero corner scraps exist),
    /// or restores the native Windows 11 8px frame when disabled.
    /// </summary>
    public static void ApplyMacOsCornerRegion(Window window, bool enableMacOs, double cornerRadiusDip = 22.0)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        // When AllowsTransparency is true (true per-pixel alpha macOS window), WPF's anti-aliased
        // RectangleGeometry clip handles the 22px corners with zero scraps and zero GDI stair-stepping.
        if (!enableMacOs || window.AllowsTransparency)
        {
            SetWindowRgn(hwnd, IntPtr.Zero, true);
            return;
        }

        double wDip = window.ActualWidth > 20 ? window.ActualWidth : window.Width;
        double hDip = window.ActualHeight > 20 ? window.ActualHeight : window.Height;
        if (wDip < 20 || hDip < 20) return;

        double dpiScale = GetDpiForWindow(hwnd) / 96.0;
        if (dpiScale <= 0.25) dpiScale = 1.0;

        int wPx = Math.Max(16, (int)Math.Round(wDip * dpiScale));
        int hPx = Math.Max(16, (int)Math.Round(hDip * dpiScale));
        int diaPx = Math.Max(16, (int)Math.Round(cornerRadiusDip * 2.0 * dpiScale));

        IntPtr rgn = CreateRoundRectRgn(0, 0, wPx + 1, hPx + 1, diaPx, diaPx);
        if (rgn != IntPtr.Zero)
        {
            if (SetWindowRgn(hwnd, rgn, true) == 0)
                DeleteObject(rgn);
        }
    }

    public static void ApplyWindows11Acrylic(
        Window window,
        bool isDark,
        bool enableAcrylic,
        bool isClearLook = false,
        double glassTransparency = 0.65,
        bool forceReapply = false,
        bool isMacOsStyle = false)
    {
        // Layered per-pixel alpha window (macOS mode) is 100% composited by WPF/D3D11 with zero DWM 8px frame
        if (window.AllowsTransparency)
            return;

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Compute accent tint alpha (0x06 .. 0xC8).
        // In Clear mode we bypass Windows 11's heavy ~75% tinted DWMSBT_TRANSIENTWINDOW and use
        // ACCENT_ENABLE_ACRYLICBLURBEHIND with ultra-low alpha (0x06..0x2C) so content behind truly shines through!
        double density = 1.0 - Math.Clamp(glassTransparency, 0.0, 1.0);
        byte accentAlpha = isClearLook
            ? (byte)Math.Clamp(6 + density * 46, 6, 56)
            : (byte)Math.Clamp(72 + density * 126, 72, 204);

        if (!forceReapply &&
            BackdropCache.TryGetValue(hwnd, out var prev) &&
            prev.IsDark == isDark &&
            prev.EnableAcrylic == enableAcrylic &&
            prev.IsClear == isClearLook &&
            prev.AccentAlpha == accentAlpha &&
            prev.IsMacOs == isMacOsStyle)
        {
            return;
        }
        BackdropCache[hwnd] = (isDark, enableAcrylic, isClearLook, accentAlpha, isMacOsStyle);

        // Keep WPF HwndSource background transparent
        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
        {
            target.BackgroundColor = Colors.Transparent;
        }

        // CRITICAL: In macOS mode, MARGINS must be 0 (NOT -1) so DWM does NOT paint its 8px glass frame
        // behind our 22px SetWindowRgn clip (which caused dark 8px corner scraps!).
        var margins = isMacOsStyle
            ? new MARGINS { cxLeftWidth = 0, cxRightWidth = 0, cyTopHeight = 0, cyBottomHeight = 0 }
            : new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);

        // In macOS mode, disable Windows 11's 8px DWM corner & border so SetWindowRgn owns the exact 22px curve.
        int cornerPref = isMacOsStyle ? DWMWCP_DONOTROUND : DWMWCP_ROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

        int borderColor = isMacOsStyle ? DWMWA_COLOR_NONE : (isDark ? 0x004A4846 : 0x00E4E2E0);
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));

        // Dark/light window chrome hint
        int dark = isDark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        if (!enableAcrylic)
        {
            SetAccentPolicy(hwnd, ACCENT_DISABLED, 0);
            int none = DWMSBT_NONE;
            DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref none, sizeof(int));
            return;
        }

        if (isClearLook || isMacOsStyle)
        {
            // Clear Liquid Glass (and macOS mode): use ACCENT_ENABLE_ACRYLICBLURBEHIND which cleanly obeys SetWindowRgn!
            int none = DWMSBT_NONE;
            DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref none, sizeof(int));

            // 0xAABBGGRR: subtle cool-white for Light tone, subtle deep slate for Dark tone
            uint bgr = isDark ? 0x00161412u : 0x00FCF9F7u;
            uint abgr = ((uint)accentAlpha << 24) | bgr;
            SetAccentPolicy(hwnd, ACCENT_ENABLE_ACRYLICBLURBEHIND, abgr);
        }
        else
        {
            // Tinted Liquid Glass (Windows 11 8px frame): higher opacity & contrast
            SetAccentPolicy(hwnd, ACCENT_DISABLED, 0);
            int backdrop = DWMSBT_TRANSIENTWINDOW;
            DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        }
    }

    private static void SetAccentPolicy(IntPtr hwnd, int accentState, uint gradientColorAbgr)
    {
        var accent = new ACCENT_POLICY
        {
            AccentState = accentState,
            AccentFlags = accentState == ACCENT_ENABLE_ACRYLICBLURBEHIND ? 2 : 0,
            GradientColor = gradientColorAbgr,
            AnimationId = 0
        };
        int size = Marshal.SizeOf<ACCENT_POLICY>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WINDOWCOMPOSITIONATTRIBDATA
            {
                Attribute = WCA_ACCENT_POLICY,
                Data = ptr,
                SizeOfData = size
            };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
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

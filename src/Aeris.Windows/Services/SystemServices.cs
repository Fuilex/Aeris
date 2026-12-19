using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Aeris.Windows.Services;

public static class AutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "Aeris";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(AppValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enabled, bool startMinimized = true)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return;

            if (enabled)
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe)) return;
                string cmd = startMinimized ? $"\"{exe}\" --minimized" : $"\"{exe}\"";
                key.SetValue(AppValueName, cmd, RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry permission issues
        }
    }
}

public static class FullscreenDndDetector
{
    private enum QUERY_USER_NOTIFICATION_STATE
    {
        QUNS_NOT_PRESENT = 1,
        QUNS_BUSY = 2,
        QUNS_RUNNING_D3D_FULL_SCREEN = 3,
        QUNS_PRESENTATION_MODE = 4,
        QUNS_ACCEPTS_NOTIFICATIONS = 5,
        QUNS_QUIET_TIME = 6,
        QUNS_APP = 7
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE pquns);

    public static bool ShouldSuppressPopup()
    {
        try
        {
            if (SHQueryUserNotificationState(out var state) != 0)
                return false;

            return state is QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                or QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY
                or QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE
                or QUERY_USER_NOTIFICATION_STATE.QUNS_QUIET_TIME;
        }
        catch
        {
            return false;
        }
    }
}

public static class SystemAppearanceReader
{
    public static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: false);
            if (key?.GetValue("AppsUseLightTheme") is int val)
                return val != 0;
        }
        catch { }
        return false; // Default dark on error
    }

    public static bool IsSystemTransparencyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: false);
            if (key?.GetValue("EnableTransparency") is int val)
                return val != 0;
        }
        catch { }
        return true;
    }
}

public sealed class GlobalHotkeyService : IDisposable
{
    private const uint WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private IntPtr _hwnd;
    private readonly Dictionary<int, Action> _handlers = new();
    private int _nextId = 9000;

    public void AttachWindow(IntPtr hwnd) => _hwnd = hwnd;

    public bool TryRegister(string gesture, Action callback)
    {
        if (_hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(gesture))
            return false;

        if (!ParseGesture(gesture, out uint mods, out uint vk))
            return false;

        int id = _nextId++;
        if (RegisterHotKey(_hwnd, id, mods | MOD_NOREPEAT, vk))
        {
            _handlers[id] = callback;
            return true;
        }
        return false;
    }

    public void UnregisterAll()
    {
        if (_hwnd == IntPtr.Zero) return;
        foreach (int id in _handlers.Keys.ToList())
        {
            UnregisterHotKey(_hwnd, id);
        }
        _handlers.Clear();
    }

    public bool HandleWindowMessage(int msg, IntPtr wParam)
    {
        if (msg == WM_HOTKEY && _handlers.TryGetValue(wParam.ToInt32(), out var action))
        {
            action();
            return true;
        }
        return false;
    }

    private static bool ParseGesture(string gesture, out uint mods, out uint vk)
    {
        mods = 0;
        vk = 0;
        var parts = gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    mods |= MOD_CONTROL;
                    break;
                case "ALT":
                    mods |= MOD_ALT;
                    break;
                case "SHIFT":
                    mods |= MOD_SHIFT;
                    break;
                default:
                    if (part.Length == 1 && char.IsLetterOrDigit(part[0]))
                    {
                        vk = char.ToUpperInvariant(part[0]);
                    }
                    else if (part.StartsWith("F", StringComparison.OrdinalIgnoreCase) &&
                             int.TryParse(part.AsSpan(1), out int fNum) && fNum is >= 1 and <= 12)
                    {
                        vk = (uint)(0x70 + (fNum - 1));
                    }
                    break;
            }
        }
        return vk != 0;
    }

    public void Dispose() => UnregisterAll();
}

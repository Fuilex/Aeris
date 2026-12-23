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

    /// <summary>Reads the Windows accent color from DWM registry as #RRGGBB (W10).</summary>
    public static string? GetWindowsAccentColorHex()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM", writable: false);
            if (key?.GetValue("AccentColor") is int abgr)
            {
                uint u = unchecked((uint)abgr);
                byte r = (byte)(u & 0xFF);
                byte g = (byte)((u >> 8) & 0xFF);
                byte b = (byte)((u >> 16) & 0xFF);
                return $"#{r:X2}{g:X2}{b:X2}";
            }
        }
        catch { }
        return null;
    }
}

public sealed class GlobalHotkeyService : IDisposable
{
    private const uint WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint uType);

    private IntPtr _hwnd;
    private readonly Dictionary<int, Action> _handlers = new();
    private readonly Dictionary<int, Aeris.Core.Models.HotkeyActionKind> _idToAction = new();
    private readonly Dictionary<Aeris.Core.Models.HotkeyActionKind, string> _registeredGestures = new();
    private int _nextId = 9000;

    public IReadOnlyDictionary<Aeris.Core.Models.HotkeyActionKind, string> RegisteredGestures => _registeredGestures;

    public static void PlayConfirmationSound()
    {
        try { MessageBeep(0x00000040 /* MB_ICONASTERISK */); } catch { }
    }

    public void AttachWindow(IntPtr hwnd) => _hwnd = hwnd;

    public static bool IsValidGesture(string? gesture) =>
        !string.IsNullOrWhiteSpace(gesture) && ParseGesture(gesture, out _, out _);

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

    public bool TryRegisterAction(
        Aeris.Core.Models.HotkeyActionKind action,
        string gesture,
        Action callback,
        out Aeris.Core.Services.HotkeyConflictKind conflict)
    {
        conflict = Aeris.Core.Services.HotkeyConflictKind.None;
        if (string.IsNullOrWhiteSpace(gesture))
            return true;

        var check = Aeris.Core.Services.HotkeyRegistryPlanner.ValidateAssignment(action, gesture, _registeredGestures);
        if (check.Conflict != Aeris.Core.Services.HotkeyConflictKind.None)
        {
            conflict = check.Conflict;
            return false;
        }

        if (_hwnd == IntPtr.Zero || !ParseGesture(check.NormalizedGesture, out uint mods, out uint vk))
        {
            conflict = Aeris.Core.Services.HotkeyConflictKind.InvalidGesture;
            return false;
        }

        int id = _nextId++;
        if (RegisterHotKey(_hwnd, id, mods | MOD_NOREPEAT, vk))
        {
            _handlers[id] = callback;
            _idToAction[id] = action;
            _registeredGestures[action] = check.NormalizedGesture;
            return true;
        }

        conflict = Aeris.Core.Services.HotkeyConflictKind.InUseByAnotherApp;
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
        _idToAction.Clear();
        _registeredGestures.Clear();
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
            string upper = part.ToUpperInvariant();
            switch (upper)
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
                case "WIN":
                case "META":
                    mods |= MOD_WIN;
                    break;
                case "SPACE": vk = 0x20; break;
                case "TAB": vk = 0x09; break;
                case "INSERT":
                case "INS": vk = 0x2D; break;
                case "DELETE":
                case "DEL": vk = 0x2E; break;
                case "HOME": vk = 0x24; break;
                case "END": vk = 0x23; break;
                case "PAGEUP":
                case "PGUP": vk = 0x21; break;
                case "PAGEDOWN":
                case "PGDN": vk = 0x22; break;
                case "UP": vk = 0x26; break;
                case "DOWN": vk = 0x28; break;
                case "LEFT": vk = 0x25; break;
                case "RIGHT": vk = 0x27; break;
                case "PAUSE": vk = 0x13; break;
                case "NUM+":
                case "ADD": vk = 0x6B; break;
                case "NUM-":
                case "SUBTRACT": vk = 0x6D; break;
                case "NUM*":
                case "MULTIPLY": vk = 0x6A; break;
                case "NUM/":
                case "DIVIDE": vk = 0x6F; break;
                case "-": vk = 0xBD; break;
                case "=": vk = 0xBB; break;
                case "[": vk = 0xDB; break;
                case "]": vk = 0xDD; break;
                case ";": vk = 0xBA; break;
                case "'": vk = 0xDE; break;
                case ",": vk = 0xBC; break;
                case ".": vk = 0xBE; break;
                case "/": vk = 0xBF; break;
                case "`":
                case "~": vk = 0xC0; break;
                case "\\": vk = 0xDC; break;
                default:
                    if (part.Length == 1 && char.IsLetterOrDigit(part[0]))
                    {
                        vk = char.ToUpperInvariant(part[0]);
                    }
                    else if (upper.StartsWith("NUM", StringComparison.Ordinal) &&
                             upper.Length == 4 && char.IsDigit(upper[3]))
                    {
                        vk = (uint)(0x60 + (upper[3] - '0'));
                    }
                    else if (upper.StartsWith("F", StringComparison.Ordinal) &&
                             int.TryParse(upper.AsSpan(1), out int fNum) && fNum is >= 1 and <= 24)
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

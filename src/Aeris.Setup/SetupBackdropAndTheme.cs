using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Aeris.Setup;

public static class SetupBackdropAndTheme
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_TRANSIENTWINDOW = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth, cxRightWidth, cyTopHeight, cyBottomHeight;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    public static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            if (key?.GetValue("AppsUseLightTheme") is int val) return val != 0;
        }
        catch { }
        return false;
    }

    public static bool IsSystemTransparencyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            if (key?.GetValue("EnableTransparency") is int val) return val != 0;
        }
        catch { }
        return true;
    }

    public static void Apply(Window window, bool isDark)
    {
        bool useAcrylic = IsSystemTransparencyEnabled();
        var res = System.Windows.Application.Current.Resources;

        if (isDark)
        {
            res["AccentBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x0A, 0x84, 0xFF));
            res["ToggleOnBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x30, 0xD1, 0x58));
            res["SuccessBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x30, 0xD1, 0x58));
            res["DangerBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x45, 0x3A));

            res["WindowTintBrush"] = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(System.Windows.Media.Color.FromArgb(useAcrylic ? (byte)112 : (byte)255, 0x13, 0x14, 0x1A), 0.0),
                    new(System.Windows.Media.Color.FromArgb(useAcrylic ? (byte)128 : (byte)255, 0x16, 0x17, 0x1D), 0.50),
                    new(System.Windows.Media.Color.FromArgb(useAcrylic ? (byte)146 : (byte)255, 0x11, 0x12, 0x17), 1.0)
                },
                new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));

            res["TopGlassSheenBrush"] = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(System.Windows.Media.Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF), 0.0),
                    new(System.Windows.Media.Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF), 0.24),
                    new(System.Windows.Media.Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.60)
                },
                new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));

            res["SurfaceBrush"] = new SolidColorBrush(useAcrylic ? System.Windows.Media.Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF) : System.Windows.Media.Color.FromRgb(0x23, 0x23, 0x28));
            res["SurfaceMutedBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            res["ControlHoverBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            res["ControlPressedBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
            res["PrimaryTextBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF5, 0xF5, 0xF7));
            res["SecondaryTextBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA4, 0xA4, 0xAC));
            res["TertiaryTextBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x74, 0x74, 0x7C));
            res["DividerBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            res["TrackBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
            res["GlassRimBrush"] = MakeRim(0x44, 0x14, 0x24);
        }
        else
        {
            res["AccentBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0x7A, 0xFF));
            res["ToggleOnBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x34, 0xC7, 0x59));
            res["SuccessBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x34, 0xC7, 0x59));
            res["DangerBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x3B, 0x30));

            res["WindowTintBrush"] = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(System.Windows.Media.Color.FromArgb(useAcrylic ? (byte)188 : (byte)255, 0xF6, 0xF6, 0xFA), 0.0),
                    new(System.Windows.Media.Color.FromArgb(useAcrylic ? (byte)210 : (byte)255, 0xEE, 0xEF, 0xF4), 1.0)
                },
                new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));

            res["TopGlassSheenBrush"] = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(System.Windows.Media.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF), 0.0),
                    new(System.Windows.Media.Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), 0.28),
                    new(System.Windows.Media.Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.62)
                },
                new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));

            res["SurfaceBrush"] = new SolidColorBrush(useAcrylic ? System.Windows.Media.Color.FromArgb(0x9E, 0xFF, 0xFF, 0xFF) : Colors.White);
            res["SurfaceMutedBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x10, 0x00, 0x00, 0x00));
            res["ControlHoverBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x18, 0x00, 0x00, 0x00));
            res["ControlPressedBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x24, 0x00, 0x00, 0x00));
            res["PrimaryTextBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1D, 0x1D, 0x1F));
            res["SecondaryTextBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x6E, 0x6E, 0x73));
            res["TertiaryTextBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8E, 0x8E, 0x93));
            res["DividerBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x14, 0x00, 0x00, 0x00));
            res["TrackBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x18, 0x00, 0x00, 0x00));
            res["GlassRimBrush"] = MakeRim(0xCC, 0x42, 0x48);
        }

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            target.BackgroundColor = Colors.Transparent;

        var margins = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);

        int corner = DWMWCP_ROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        int borderColor = isDark ? 0x0044403C : 0x00DFD8D5;
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));

        int dark = isDark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        int backdrop = useAcrylic ? DWMSBT_TRANSIENTWINDOW : DWMSBT_NONE;
        DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
    }

    private static LinearGradientBrush MakeRim(byte a0, byte a1, byte a2) => new(
        new GradientStopCollection
        {
            new(System.Windows.Media.Color.FromArgb(a0, 255, 255, 255), 0.0),
            new(System.Windows.Media.Color.FromArgb(a1, 255, 255, 255), 0.48),
            new(System.Windows.Media.Color.FromArgb(a2, 255, 255, 255), 1.0)
        },
        new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));
}

public sealed class SpringValue
{
    private double _value;
    private double _velocity;
    private double _target;
    private double _dampingRatio;
    private double _response;
    private bool _isSettled = true;

    public double Value => _value;
    public double Target => _target;
    public bool IsSettled => _isSettled;
    public Action<double, double>? Updated { get; set; }
    public Action? Settled { get; set; }

    public SpringValue(double initial = 0, double dampingRatio = 0.9, double response = 0.34)
    {
        _value = initial;
        _target = initial;
        _dampingRatio = Math.Clamp(dampingRatio, 0.25, 2.0);
        _response = Math.Max(0.05, response);
    }

    public void Configure(double dampingRatio, double response)
    {
        _dampingRatio = Math.Clamp(dampingRatio, 0.25, 2.0);
        _response = Math.Max(0.05, response);
    }

    public void SnapTo(double v)
    {
        _value = v;
        _target = v;
        _velocity = 0;
        _isSettled = true;
        Updated?.Invoke(_value, 0);
    }

    public void SetTarget(double target)
    {
        _target = target;
        if (Math.Abs(_value - _target) < 0.0005 && Math.Abs(_velocity) < 0.005)
        {
            _value = _target;
            _velocity = 0;
            _isSettled = true;
            Updated?.Invoke(_value, 0);
            Settled?.Invoke();
            return;
        }
        _isSettled = false;
        SpringTicker.Register(this);
    }

    internal bool Step(double dt)
    {
        if (_isSettled) return false;
        int steps = dt > 0.012 ? 3 : 2;
        double subDt = dt / steps;
        double omega = (2.0 * Math.PI) / _response;
        double k = omega * omega;
        double c = 2.0 * _dampingRatio * omega;

        for (int i = 0; i < steps; i++)
        {
            double disp = _value - _target;
            double accel = -k * disp - c * _velocity;
            _velocity += accel * subDt;
            _value += _velocity * subDt;
        }

        double eps = Math.Max(0.0008, Math.Abs(_target) * 0.0004);
        if (Math.Abs(_value - _target) <= eps && Math.Abs(_velocity) <= 0.025)
        {
            _value = _target;
            _velocity = 0;
            _isSettled = true;
            Updated?.Invoke(_value, 0);
            Settled?.Invoke();
            return false;
        }
        Updated?.Invoke(_value, _velocity);
        return true;
    }
}

public static class SpringTicker
{
    private static readonly List<SpringValue> Active = [];
    private static readonly object Gate = new();
    private static bool _hooked;
    private static long _lastTicks;

    public static bool ReduceMotion => !SystemParameters.ClientAreaAnimation;

    public static void Register(SpringValue spring)
    {
        lock (Gate)
        {
            if (!Active.Contains(spring))
                Active.Add(spring);

            if (!_hooked)
            {
                _hooked = true;
                _lastTicks = Stopwatch.GetTimestamp();
                CompositionTarget.Rendering += OnRender;
            }
        }
    }

    private static void OnRender(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = (now - _lastTicks) / (double)Stopwatch.Frequency;
        _lastTicks = now;
        if (dt <= 0) return;
        if (dt > 0.05) dt = 0.016667;

        List<SpringValue> snap;
        lock (Gate) { snap = [.. Active]; }
        foreach (var s in snap) s.Step(dt);

        lock (Gate)
        {
            Active.RemoveAll(s => s.IsSettled);
            if (Active.Count == 0 && _hooked)
            {
                _hooked = false;
                CompositionTarget.Rendering -= OnRender;
            }
        }
    }

    public static void AttachPressScale(FrameworkElement el, double pressedScale = 0.96)
    {
        var scale = new ScaleTransform(1.0, 1.0);
        el.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
        el.RenderTransform = scale;

        var sp = new SpringValue(1.0, 0.78, 0.22)
        {
            Updated = (v, _) => { scale.ScaleX = v; scale.ScaleY = v; }
        };

        el.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (ReduceMotion) return;
            sp.Configure(0.92, 0.14);
            sp.SetTarget(pressedScale);
        };
        el.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (ReduceMotion) return;
            sp.Configure(0.76, 0.26);
            sp.SetTarget(1.0);
        };
        el.MouseLeave += (_, _) =>
        {
            if (ReduceMotion) return;
            sp.Configure(0.84, 0.24);
            sp.SetTarget(1.0);
        };
    }
}

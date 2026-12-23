using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Aeris.App.Motion;

/// <summary>
/// iOS 26 / iOS 27 progressive scroll-edge dissolve for WPF ScrollViewers.
/// Uses a zero-allocation dynamic OpacityMask so scrolled content smoothly fades into ANY
/// background (Obsidian Dark, Light, animated GPU auras, or transparent Liquid Glass Acrylic)
/// without leaving opaque color seams, while optionally driving subtle theme-aware top/bottom scrims.
/// </summary>
public static class ScrollEdgeFadeBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(ScrollEdgeFadeBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static readonly DependencyProperty TopFadeHeightProperty =
        DependencyProperty.RegisterAttached(
            "TopFadeHeight",
            typeof(double),
            typeof(ScrollEdgeFadeBehavior),
            new PropertyMetadata(64.0));

    public static readonly DependencyProperty BottomFadeHeightProperty =
        DependencyProperty.RegisterAttached(
            "BottomFadeHeight",
            typeof(double),
            typeof(ScrollEdgeFadeBehavior),
            new PropertyMetadata(42.0));

    public static readonly DependencyProperty TopScrimProperty =
        DependencyProperty.RegisterAttached(
            "TopScrim",
            typeof(UIElement),
            typeof(ScrollEdgeFadeBehavior),
            new PropertyMetadata(null));

    public static readonly DependencyProperty BottomScrimProperty =
        DependencyProperty.RegisterAttached(
            "BottomScrim",
            typeof(UIElement),
            typeof(ScrollEdgeFadeBehavior),
            new PropertyMetadata(null));

    public static readonly DependencyProperty TopBlurProperty =
        DependencyProperty.RegisterAttached(
            "TopBlur",
            typeof(UIElement),
            typeof(ScrollEdgeFadeBehavior),
            new PropertyMetadata(null));

    public static readonly DependencyProperty BottomBlurProperty =
        DependencyProperty.RegisterAttached(
            "BottomBlur",
            typeof(UIElement),
            typeof(ScrollEdgeFadeBehavior),
            new PropertyMetadata(null));

    private static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached(
            "State",
            typeof(EdgeFadeState),
            typeof(ScrollEdgeFadeBehavior),
            new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    public static double GetTopFadeHeight(DependencyObject obj) => (double)obj.GetValue(TopFadeHeightProperty);
    public static void SetTopFadeHeight(DependencyObject obj, double value) => obj.SetValue(TopFadeHeightProperty, value);

    public static double GetBottomFadeHeight(DependencyObject obj) => (double)obj.GetValue(BottomFadeHeightProperty);
    public static void SetBottomFadeHeight(DependencyObject obj, double value) => obj.SetValue(BottomFadeHeightProperty, value);

    public static UIElement? GetTopScrim(DependencyObject obj) => (UIElement?)obj.GetValue(TopScrimProperty);
    public static void SetTopScrim(DependencyObject obj, UIElement? value) => obj.SetValue(TopScrimProperty, value);

    public static UIElement? GetBottomScrim(DependencyObject obj) => (UIElement?)obj.GetValue(BottomScrimProperty);
    public static void SetBottomScrim(DependencyObject obj, UIElement? value) => obj.SetValue(BottomScrimProperty, value);

    public static UIElement? GetTopBlur(DependencyObject obj) => (UIElement?)obj.GetValue(TopBlurProperty);
    public static void SetTopBlur(DependencyObject obj, UIElement? value) => obj.SetValue(TopBlurProperty, value);

    public static UIElement? GetBottomBlur(DependencyObject obj) => (UIElement?)obj.GetValue(BottomBlurProperty);
    public static void SetBottomBlur(DependencyObject obj, UIElement? value) => obj.SetValue(BottomBlurProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer sv) return;

        if ((bool)e.NewValue)
        {
            var state = (EdgeFadeState?)sv.GetValue(StateProperty);
            if (state is null)
            {
                state = new EdgeFadeState(sv);
                sv.SetValue(StateProperty, state);
            }
            state.Attach();
        }
        else
        {
            var state = (EdgeFadeState?)sv.GetValue(StateProperty);
            state?.Detach();
            sv.ClearValue(UIElement.OpacityMaskProperty);
        }
    }

    private sealed class EdgeFadeState
    {
        private const double RampDistanceDip = 26.0;

        private readonly ScrollViewer _sv;
        private readonly LinearGradientBrush _mask;
        private readonly GradientStop _s0;
        private readonly GradientStop _s1;
        private readonly GradientStop _s2;
        private readonly GradientStop _s3;
        private readonly GradientStop _s4;
        private readonly GradientStop _s5;
        private readonly GradientStop _s6;
        private readonly GradientStop _s7;
        private bool _attached;

        public EdgeFadeState(ScrollViewer sv)
        {
            _sv = sv;
            _s0 = new GradientStop(Colors.Black, 0.0);
            _s1 = new GradientStop(Colors.Black, 0.02);
            _s2 = new GradientStop(Colors.Black, 0.05);
            _s3 = new GradientStop(Colors.Black, 0.09);
            _s4 = new GradientStop(Colors.Black, 0.91);
            _s5 = new GradientStop(Colors.Black, 0.95);
            _s6 = new GradientStop(Colors.Black, 0.98);
            _s7 = new GradientStop(Colors.Black, 1.0);

            _mask = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                MappingMode = BrushMappingMode.RelativeToBoundingBox,
                GradientStops = [_s0, _s1, _s2, _s3, _s4, _s5, _s6, _s7]
            };
        }

        public void Attach()
        {
            if (_attached) return;
            _attached = true;
            _sv.OpacityMask = _mask;
            _sv.ScrollChanged += OnScrollOrSizeChanged;
            _sv.SizeChanged += OnScrollOrSizeChanged;
            _sv.Loaded += OnLoaded;
            UpdateMask();
        }

        public void Detach()
        {
            if (!_attached) return;
            _attached = false;
            _sv.ScrollChanged -= OnScrollOrSizeChanged;
            _sv.SizeChanged -= OnScrollOrSizeChanged;
            _sv.Loaded -= OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e) => UpdateMask();
        private void OnScrollOrSizeChanged(object sender, RoutedEventArgs e) => UpdateMask();

        private void UpdateMask()
        {
            double h = _sv.ActualHeight;
            if (h < 32.0) return;

            double topFadePx = Math.Clamp(GetTopFadeHeight(_sv), 12.0, h * 0.30);
            double botFadePx = Math.Clamp(GetBottomFadeHeight(_sv), 12.0, h * 0.25);

            double topFrac = topFadePx / h;
            double botFrac = botFadePx / h;

            double topT = SmoothStep(Math.Clamp(_sv.VerticalOffset / RampDistanceDip, 0.0, 1.0));
            double remaining = Math.Max(0.0, _sv.ScrollableHeight - _sv.VerticalOffset);
            double botT = _sv.ScrollableHeight > 1.0
                ? SmoothStep(Math.Clamp(remaining / RampDistanceDip, 0.0, 1.0))
                : 0.0;

            // True iOS 26 progressive top dissolve:
            // 0..44% (under the floating header) vanishes completely, then melts smoothly 44%..100% below the header
            _s0.Offset = 0.0;
            _s1.Offset = topFrac * 0.44;
            _s2.Offset = topFrac * 0.72;
            _s3.Offset = topFrac;

            _s0.Color = AlphaMask(1.0 - topT * 1.00);
            _s1.Color = AlphaMask(1.0 - topT * 0.98);
            _s2.Color = AlphaMask(1.0 - topT * 0.50);
            _s3.Color = Colors.Black;

            // True iOS 26 progressive bottom dissolve
            _s4.Offset = 1.0 - botFrac;
            _s5.Offset = 1.0 - botFrac * 0.55;
            _s6.Offset = 1.0 - botFrac * 0.18;
            _s7.Offset = 1.0;

            _s4.Color = Colors.Black;
            _s5.Color = AlphaMask(1.0 - botT * 0.48);
            _s6.Color = AlphaMask(1.0 - botT * 0.90);
            _s7.Color = AlphaMask(1.0 - botT * 1.00);

            if (GetTopScrim(_sv) is { } topScrim)
                topScrim.Opacity = topT;

            if (GetBottomScrim(_sv) is { } botScrim)
                botScrim.Opacity = botT;

            if (GetTopBlur(_sv) is { } topBlur)
                topBlur.Opacity = topT * 0.92;

            if (GetBottomBlur(_sv) is { } botBlur)
                botBlur.Opacity = botT * 0.88;
        }

        private static double SmoothStep(double x) => x * x * (3.0 - 2.0 * x);

        private static Color AlphaMask(double opacity)
        {
            byte a = (byte)Math.Clamp(Math.Round(opacity * 255.0), 0, 255);
            return Color.FromArgb(a, 0, 0, 0);
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Aeris.App.Motion;

namespace Aeris.App.Controls;

/// <summary>
/// Apple iOS 26 / iOS 27 AirPods Volume Slider with native 60–240 Hz spring physics:
/// - Smoothly damped elastic fill bar (zero stepping on click, scroll, or drag)
/// - Tactile vertical expansion & rubber-band overdrag at 0% / 100% bounds
/// - Per-wave spring-animated speaker.wave.3.fill icon with smooth dark/light color crossfade
/// - Exact full-width rounded pill clipping so 100% fills edge-to-edge without any right-edge crop
/// </summary>
public partial class AppleVolumeSlider : UserControl
{
    private readonly SpringValue _fillSpring;
    private readonly SpringValue _expandSpring;
    private readonly SpringValue _overdragSpring;
    private readonly SpringValue _wave1Spring;
    private readonly SpringValue _wave2Spring;
    private readonly SpringValue _wave3Spring;
    private readonly SpringValue _muteXSpring;
    private readonly SpringValue _speakerBounce;
    private readonly SpringValue _iconOnWhiteSpring;

    private readonly SolidColorBrush _iconBrush = new(Color.FromRgb(0x1A, 0x1A, 0x1E));
    private readonly RectangleGeometry _clipGeom = new();

    private double _targetLevel = 0.5;
    private double _clipW = -1;
    private double _clipH = -1;
    private bool _isMuted;
    private bool _isDragging;
    private bool _isAvailable = true;
    private bool _hardwareGlassActive;
    private bool _hasInitializedState;
    private int _lastWaveBucket = -1;
    private long _lastUserInteractionMs;

    public event EventHandler<float>? VolumeChangedByUser;
    public event EventHandler? MuteToggleRequested;
    public event EventHandler? VisualStateChanged;

    public bool IsDragging => _isDragging;

    public bool IsAnimating =>
        _isDragging ||
        !_fillSpring.IsSettled ||
        !_expandSpring.IsSettled ||
        !_overdragSpring.IsSettled ||
        !_wave1Spring.IsSettled ||
        !_wave2Spring.IsSettled ||
        !_wave3Spring.IsSettled ||
        !_muteXSpring.IsSettled ||
        !_speakerBounce.IsSettled ||
        !_iconOnWhiteSpring.IsSettled;

    public AppleVolumeSlider()
    {
        InitializeComponent();

        // Bind a single live brush so smooth color crossfades cost zero allocations
        SpeakerBase.Fill = _iconBrush;
        Wave1.Stroke = _iconBrush;
        Wave2.Stroke = _iconBrush;
        Wave3.Stroke = _iconBrush;
        MuteX.Stroke = _iconBrush;

        _fillSpring = new SpringValue(0.5, dampingRatio: 0.86, response: 0.16)
        {
            Updated = (_, _) => ApplyFillVisual(),
            Settled = ApplyFillVisual
        };

        _expandSpring = new SpringValue(0.0, dampingRatio: 0.78, response: 0.22)
        {
            Updated = (_, _) => ApplyTransformVisual(),
            Settled = ApplyTransformVisual
        };

        _overdragSpring = new SpringValue(0.0, dampingRatio: 0.72, response: 0.24)
        {
            Updated = (_, _) => ApplyTransformVisual(),
            Settled = ApplyTransformVisual
        };

        _wave1Spring = new SpringValue(1.0, dampingRatio: 0.82, response: 0.19)
        {
            Updated = (v, _) => ApplyWaveTransform(Wave1, Wave1Scale, v)
        };
        _wave2Spring = new SpringValue(1.0, dampingRatio: 0.82, response: 0.21)
        {
            Updated = (v, _) => ApplyWaveTransform(Wave2, Wave2Scale, v)
        };
        _wave3Spring = new SpringValue(0.0, dampingRatio: 0.82, response: 0.23)
        {
            Updated = (v, _) => ApplyWaveTransform(Wave3, Wave3Scale, v)
        };
        _muteXSpring = new SpringValue(0.0, dampingRatio: 0.78, response: 0.18)
        {
            Updated = (v, _) => ApplyWaveTransform(MuteX, MuteXScale, v)
        };

        _speakerBounce = new SpringValue(1.0, dampingRatio: 0.68, response: 0.22)
        {
            Updated = (s, _) =>
            {
                double clamped = Math.Clamp(s, 0.78, 1.16);
                SpeakerBounceScale.ScaleX = clamped;
                SpeakerBounceScale.ScaleY = clamped;
            }
        };

        _iconOnWhiteSpring = new SpringValue(1.0, dampingRatio: 1.0, response: 0.14)
        {
            Updated = (t, _) => ApplyIconColor(t)
        };

        ClipHost.SizeChanged += (_, _) =>
        {
            UpdateClipGeometry();
            ApplyFillVisual();
        };
        Loaded += (_, _) =>
        {
            UpdateClipGeometry();
            ApplyFillVisual();
            ApplyIconColor(_iconOnWhiteSpring.Value);
        };
    }

    public void SetHardwareGlassActive(bool active)
    {
        if (_hardwareGlassActive == active) return;
        _hardwareGlassActive = active;
        if (active)
        {
            // Zero border thickness in GPU mode so ClipHost spans 100% of TrackBorder with zero right-edge clipping!
            TrackBorder.Background = Brushes.Transparent;
            TrackBorder.BorderBrush = Brushes.Transparent;
            TrackBorder.BorderThickness = new Thickness(0);
        }
        else
        {
            TrackBorder.SetResourceReference(Border.BackgroundProperty, "VolumeTrackBrush");
            TrackBorder.SetResourceReference(Border.BorderBrushProperty, "GlassRimBrush");
            TrackBorder.BorderThickness = new Thickness(0.9);
        }
        FillBar.Opacity = 1.0;
        UpdateClipGeometry();
        ApplyFillVisual();
        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool TryGetGlassState(
        Visual viewportRoot,
        out Rect trackRect,
        out float stretchX,
        out float scaleY,
        out bool isDragging,
        out float opacity)
    {
        trackRect = Rect.Empty;
        stretchX = 1.0f;
        scaleY = 1.0f;
        isDragging = _isDragging;
        opacity = _isAvailable ? 1.0f : 0.45f;
        if (!IsVisible || TrackBorder.ActualWidth < 10) return false;
        try
        {
            double expand = Math.Clamp(_expandSpring.Value, 0.0, 1.0);
            double over = Math.Clamp(_overdragSpring.Value, -1.0, 1.0);
            double sx = 1.0 + expand * 0.010 + Math.Abs(over) * 0.022;
            double sy = 1.0 + expand * 0.085 - Math.Abs(over) * 0.025;
            double shiftX = over * 5.0;

            double baseW = TrackBorder.ActualWidth;
            double baseH = TrackBorder.ActualHeight;
            double effW = baseW * sx;
            double effH = baseH * sy;

            // TransformToAncestor already includes RenderTransform (SliderScale + SliderShift)
            Point center = TrackBorder.TransformToAncestor(viewportRoot).Transform(new Point(baseW * 0.5, baseH * 0.5));
            trackRect = new Rect(center.X - effW * 0.5, center.Y - effH * 0.5, effW, effH);
            stretchX = 1.0f;
            scaleY = 1.0f;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void SetState(float level01, bool isMuted, bool isAvailable)
    {
        _isAvailable = isAvailable;
        bool muteChanged = _isMuted != isMuted;
        _isMuted = isMuted;

        bool recentUserInput = (Environment.TickCount64 - _lastUserInteractionMs) < 220;
        if (!_isDragging && (!recentUserInput || muteChanged))
        {
            _targetLevel = Math.Clamp(level01, 0f, 1f);
        }

        TrackBorder.Opacity = isAvailable ? 1.0 : 0.45;
        TrackBorder.IsEnabled = isAvailable;

        if (_isDragging || (recentUserInput && !muteChanged))
            return;

        double effective = _isMuted ? 0.0 : _targetLevel;
        if (!_hasInitializedState || SpringScheduler.ShouldReduceMotion)
        {
            _hasInitializedState = true;
            _fillSpring.SnapTo(effective);
            UpdateWaveTargets(effective, snap: true, triggerBounce: false);
            ApplyFillVisual();
        }
        else
        {
            _fillSpring.Configure(0.86, 0.17);
            _fillSpring.SetTarget(effective);
            UpdateWaveTargets(effective, snap: false, triggerBounce: muteChanged);
        }
    }

    public void RefreshTheme()
    {
        ApplyIconColor(_iconOnWhiteSpring.Value);
    }

    private void UpdateClipGeometry()
    {
        double w = ClipHost.ActualWidth;
        double h = ClipHost.ActualHeight;
        if (w < 10 || h < 10) return;
        if (Math.Abs(w - _clipW) < 0.25 && Math.Abs(h - _clipH) < 0.25) return;

        _clipW = w;
        _clipH = h;
        double r = h * 0.5;
        _clipGeom.Rect = new Rect(0, 0, w, h);
        _clipGeom.RadiusX = r;
        _clipGeom.RadiusY = r;
        ClipHost.Clip = _clipGeom;
    }

    private void ApplyFillVisual()
    {
        double w = ClipHost.ActualWidth;
        if (w < 10) return;
        UpdateClipGeometry();

        double val = Math.Clamp(_fillSpring.Value, 0.0, 1.0);
        // Overshoot width by 1 DIP at 100% so ClipHost's exact pill geometry produces a razor-clean symmetric right semicircle at any DPI!
        double fillW = val <= 0.002 ? 0.0 : (val >= 0.995 ? w + 1.0 : w * val);
        FillBar.Width = fillW;

        double targetOnWhite = fillW >= 28.0 ? 1.0 : 0.0;
        if (Math.Abs(_iconOnWhiteSpring.Target - targetOnWhite) > 0.01)
        {
            if (SpringScheduler.ShouldReduceMotion)
                _iconOnWhiteSpring.SnapTo(targetOnWhite);
            else
                _iconOnWhiteSpring.SetTarget(targetOnWhite);
        }

        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyTransformVisual()
    {
        double expand = Math.Clamp(_expandSpring.Value, 0.0, 1.0);
        double over = Math.Clamp(_overdragSpring.Value, -1.0, 1.0);
        SliderScale.ScaleX = 1.0 + expand * 0.010 + Math.Abs(over) * 0.022;
        SliderScale.ScaleY = 1.0 + expand * 0.085 - Math.Abs(over) * 0.025;
        SliderShift.X = over * 5.0;
        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateWaveTargets(double effectiveLevel, bool snap, bool triggerBounce)
    {
        bool muted = _isMuted || effectiveLevel <= 0.005;
        int bucket = muted ? 0 : effectiveLevel < 0.33 ? 1 : effectiveLevel < 0.66 ? 2 : 3;

        double w1 = bucket >= 1 ? 1.0 : 0.0;
        double w2 = bucket >= 2 ? 1.0 : 0.0;
        double w3 = bucket >= 3 ? 1.0 : 0.0;
        double mx = bucket == 0 ? 1.0 : 0.0;

        if (snap || SpringScheduler.ShouldReduceMotion)
        {
            _wave1Spring.SnapTo(w1);
            _wave2Spring.SnapTo(w2);
            _wave3Spring.SnapTo(w3);
            _muteXSpring.SnapTo(mx);
        }
        else
        {
            _wave1Spring.SetTarget(w1);
            _wave2Spring.SetTarget(w2);
            _wave3Spring.SetTarget(w3);
            _muteXSpring.SetTarget(mx);

            if ((triggerBounce || (_lastWaveBucket >= 0 && bucket != _lastWaveBucket)) && !SpringScheduler.ShouldReduceMotion)
            {
                // Delicate SF Symbols bounce pulse when crossing wave tiers or toggling mute
                _speakerBounce.SnapTo(bucket == 0 ? 0.88 : 0.93);
                _speakerBounce.SetTarget(1.0);
            }
        }
        _lastWaveBucket = bucket;
    }

    private static void ApplyWaveTransform(System.Windows.Shapes.Path path, ScaleTransform scale, double v)
    {
        double clamped = Math.Clamp(v, 0.0, 1.0);
        path.Opacity = clamped;
        double s = 0.58 + 0.42 * clamped;
        scale.ScaleX = s;
        scale.ScaleY = s;
    }

    private void ApplyIconColor(double onWhiteT)
    {
        double t = Math.Clamp(onWhiteT, 0.0, 1.0);
        Color darkOnWhite = TryGetBrushColor("VolumeIconBrush", Color.FromRgb(0x1A, 0x1A, 0x1E));
        Color lightOnTrack = TryGetBrushColor("VolumeIconEmptyBrush", Color.FromRgb(0xF5, 0xF5, 0xF7));

        _iconBrush.Color = Color.FromArgb(
            (byte)(lightOnTrack.A + (darkOnWhite.A - lightOnTrack.A) * t),
            (byte)(lightOnTrack.R + (darkOnWhite.R - lightOnTrack.R) * t),
            (byte)(lightOnTrack.G + (darkOnWhite.G - lightOnTrack.G) * t),
            (byte)(lightOnTrack.B + (darkOnWhite.B - lightOnTrack.B) * t));
    }

    private static Color TryGetBrushColor(string key, Color fallback) =>
        Application.Current.Resources[key] is SolidColorBrush sb ? sb.Color : fallback;

    private void OnMuteMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isAvailable) return;
        e.Handled = true;
        if (!SpringScheduler.ShouldReduceMotion)
        {
            _speakerBounce.SnapTo(0.84);
            _speakerBounce.SetTarget(1.0);
        }
        MuteToggleRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnTrackMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isAvailable) return;
        _isDragging = true;
        TrackBorder.CaptureMouse();
        if (!SpringScheduler.ShouldReduceMotion)
        {
            _expandSpring.Configure(0.82, 0.20);
            _expandSpring.SetTarget(1.0);
        }
        ApplyPointerPosition(e.GetPosition(ClipHost).X, isInitialClick: true);
        e.Handled = true;
    }

    private void OnTrackMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        ApplyPointerPosition(e.GetPosition(ClipHost).X, isInitialClick: false);
    }

    private void OnTrackMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        EndDrag();
        e.Handled = true;
    }

    private void OnLostCapture(object sender, MouseEventArgs e) => EndDrag();

    private void EndDrag()
    {
        if (!_isDragging) return;
        _isDragging = false;
        if (TrackBorder.IsMouseCaptured)
            TrackBorder.ReleaseMouseCapture();
        if (!SpringScheduler.ShouldReduceMotion)
        {
            _expandSpring.Configure(0.76, 0.26);
            _expandSpring.SetTarget(0.0);
            _overdragSpring.Configure(0.70, 0.26);
            _overdragSpring.SetTarget(0.0);
        }
        else
        {
            _expandSpring.SnapTo(0.0);
            _overdragSpring.SnapTo(0.0);
        }
        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_isAvailable) return;
        _lastUserInteractionMs = Environment.TickCount64;
        double delta = e.Delta > 0 ? 0.05 : -0.05;
        double raw = _targetLevel + delta;
        double next = Math.Clamp(raw, 0.0, 1.0);
        _targetLevel = next;
        if (_isMuted && next > 0.01) _isMuted = false;

        if (SpringScheduler.ShouldReduceMotion)
        {
            _fillSpring.SnapTo(next);
        }
        else
        {
            _fillSpring.Configure(0.84, 0.16);
            _fillSpring.SetTarget(next);
            if (raw > 1.0 || raw < 0.0)
            {
                _overdragSpring.SnapTo(raw > 1.0 ? 0.35 : -0.35);
                _overdragSpring.SetTarget(0.0);
            }
        }

        UpdateWaveTargets(next, snap: false, triggerBounce: false);
        VolumeChangedByUser?.Invoke(this, (float)next);
        e.Handled = true;
    }

    private void ApplyPointerPosition(double x, bool isInitialClick)
    {
        double w = ClipHost.ActualWidth;
        if (w <= 1) return;
        _lastUserInteractionMs = Environment.TickCount64;

        double raw = x / w;
        double next = Math.Clamp(raw, 0.0, 1.0);
        _targetLevel = next;
        if (_isMuted && next > 0.01) _isMuted = false;

        if (SpringScheduler.ShouldReduceMotion)
        {
            _fillSpring.SnapTo(next);
            _overdragSpring.SnapTo(0.0);
        }
        else
        {
            // Initial jump uses silky Apple spring; live drag tracks tightly at 60-240Hz without jitter!
            _fillSpring.Configure(isInitialClick ? 0.85 : 0.94, isInitialClick ? 0.15 : 0.065);
            _fillSpring.SetTarget(next);

            // Subtle rubber-band stretch when dragging past 0% or 100%
            double over = raw < 0.0
                ? -Math.Min(1.0, Math.Sqrt(-raw * 1.4))
                : raw > 1.0
                    ? Math.Min(1.0, Math.Sqrt((raw - 1.0) * 1.4))
                    : 0.0;
            _overdragSpring.Configure(0.84, 0.16);
            _overdragSpring.SetTarget(over);
        }

        UpdateWaveTargets(next, snap: false, triggerBounce: false);
        VolumeChangedByUser?.Invoke(this, (float)next);
    }
}

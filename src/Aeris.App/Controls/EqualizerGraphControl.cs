using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Aeris.App.Motion;
using Aeris.Core.Models;

namespace Aeris.App.Controls;

/// <summary>
/// Native iOS 27 AirPods 3-band hardware equalizer spline graph rendered with 60-240 Hz
/// damped harmonic springs, vertical thermal-aqua height color mapping, cyan dotted neutral baseline,
/// fading dashed vertical rails, soft active-column halo, and Liquid Glass drag rings.
/// </summary>
public sealed class EqualizerGraphControl : FrameworkElement
{
    private const double GraphTopPad = 24.0;
    private const double GraphBottomLabelArea = 38.0;
    private const double NodeRadius = 8.8;
    private const double HitRadius = 26.0;
    private const int SpectrumBarCount = 48;

    // 60-240 Hz springs for smooth visual interpolation of Low / Mid / High (0..100)
    private readonly SpringValue[] _bandSprings = new SpringValue[3];
    private readonly SpringValue[] _haloSprings = new SpringValue[3];
    private readonly SpringValue _focusColumnSpring = new(1.0, 0.84, 0.28); // defaults to MID column (index 1)

    private readonly DispatcherTimer _throttleTimer;
    private readonly int[] _logicalValues = [50, 50, 50];
    private readonly int[] _lastSentValues = [50, 50, 50];
    private readonly float[] _spectrumBars = new float[SpectrumBarCount];
    private long _lastSpectrumTick;
    private bool _hasActiveSpectrum;

    private int _draggedBand = -1;
    private int _hoveredBand = -1;
    private bool _hasPendingSend;
    private bool _isInteractive = true;
    private string[] _labels = ["LOW", "MID", "HIGH"];

    // Cached frozen rendering resources for zero-allocation 144-240 Hz dragging
    private static readonly Typeface CachedLabelTypeface = new(
        new FontFamily("SF Pro Display, Inter, Segoe UI Variable Display, Segoe UI"),
        FontStyles.Normal,
        FontWeights.SemiBold,
        FontStretches.Normal);
    private bool _cachedIsDark = true;
    private double _cachedTopY = -1;
    private double _cachedBottomY = -1;
    private Pen? _cachedGlowPen;
    private Pen? _cachedCurveCutoutPen;
    private Pen? _cachedMainPen;
    private LinearGradientBrush? _cachedSpectrumBrush;
    private Pen[]? _cachedRailPens;
    private LinearGradientBrush? _cachedColumnGlow;
    private Pen? _cachedNodeRimPen;

    public event EventHandler<(int Low, int Mid, int High)>? BandsChanged;

    public EqualizerGraphControl()
    {
        Height = 250;
        Cursor = Cursors.Hand;
        ClipToBounds = false;

        for (int i = 0; i < 3; i++)
        {
            _bandSprings[i] = new SpringValue(50.0, dampingRatio: 0.86, response: 0.26)
            {
                Updated = (_, _) => InvalidateVisual()
            };
            _haloSprings[i] = new SpringValue(0.0, dampingRatio: 0.80, response: 0.22)
            {
                Updated = (_, _) => InvalidateVisual()
            };
        }

        _focusColumnSpring.Updated = (_, _) => InvalidateVisual();

        // Real-time throttled live-write timer (~85 ms) matching Apple/LibrePods responsiveness
        // without flooding the L2CAP Bluetooth channel while dragging.
        _throttleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(85) };
        _throttleTimer.Tick += (_, _) => FlushPendingLiveWrite();
    }

    public int Low => _logicalValues[0];
    public int Mid => _logicalValues[1];
    public int High => _logicalValues[2];
    public bool IsDragging => _draggedBand >= 0;
    public bool HasActiveSpectrum => _hasActiveSpectrum;

    public void SetLabels(string low, string mid, string high)
    {
        _labels = [low, mid, high];
        InvalidateVisual();
    }

    public void SetInteractive(bool interactive)
    {
        _isInteractive = interactive;
        Opacity = interactive ? 1.0 : 0.45;
        Cursor = interactive ? Cursors.Hand : Cursors.Arrow;
        InvalidateVisual();
    }

    /// <summary>
    /// Updates bands from AirPods hardware state (ignored while the user is actively dragging
    /// so incoming echoes never fight the pointer).
    /// </summary>
    public void SetBands(int low, int mid, int high, bool animate = true)
    {
        if (_draggedBand >= 0) return;

        int[] incoming =
        [
            Math.Clamp(low, 0, 100),
            Math.Clamp(mid, 0, 100),
            Math.Clamp(high, 0, 100)
        ];

        for (int i = 0; i < 3; i++)
        {
            _logicalValues[i] = incoming[i];
            _lastSentValues[i] = incoming[i];
            if (!animate || SpringScheduler.ShouldReduceMotion)
                _bandSprings[i].SnapTo(incoming[i]);
            else
                _bandSprings[i].SetTarget(incoming[i]);
        }

        InvalidateVisual();
    }

    public void RefreshTheme()
    {
        _cachedTopY = -1;
        InvalidateVisual();
    }

    /// <summary>
    /// Feeds live 48-band audio spectrum magnitudes (0..1) from WASAPI loopback and smoothly
    /// interpolates each bar using frame-rate-independent exponential damping (locked 60 fps fluid motion).
    /// When silent, bars smoothly collapse back into the horizontal dotted baseline and stop repainting.
    /// </summary>
    public void UpdateSpectrum(ReadOnlySpan<float> targetBars, bool hasSignal)
    {
        if (targetBars.Length < SpectrumBarCount) return;

        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double dt = _lastSpectrumTick == 0
            ? 0.008
            : Math.Clamp((now - _lastSpectrumTick) / (double)System.Diagnostics.Stopwatch.Frequency, 0.002, 0.033);
        _lastSpectrumTick = now;

        // Native 60-240 Hz crisp response: instant beat punch (15 ms rise), lively clean decay (65 ms fall)
        float alphaRise = (float)(1.0 - Math.Exp(-dt / 0.015));
        float alphaFall = (float)(1.0 - Math.Exp(-dt / 0.065));

        bool anyVisual = false;
        bool changed = false;

        for (int i = 0; i < SpectrumBarCount; i++)
        {
            float target = hasSignal ? Math.Clamp(targetBars[i], 0f, 1f) : 0f;
            float cur = _spectrumBars[i];
            float alpha = target > cur ? alphaRise : alphaFall;
            float next = cur + (target - cur) * alpha;
            if (next < 0.003f && target == 0f) next = 0f;

            if (MathF.Abs(next - cur) > 0.0008f)
                changed = true;

            _spectrumBars[i] = next;
            if (next > 0.004f)
                anyVisual = true;
        }

        if (_hasActiveSpectrum != anyVisual)
        {
            _hasActiveSpectrum = anyVisual;
            changed = true;
        }

        if (changed)
            InvalidateVisual();
    }

    public void ClearSpectrum()
    {
        _lastSpectrumTick = 0;
        bool hadAny = _hasActiveSpectrum;
        for (int i = 0; i < SpectrumBarCount; i++)
        {
            if (_spectrumBars[i] > 0f)
            {
                _spectrumBars[i] = 0f;
                hadAny = true;
            }
        }
        _hasActiveSpectrum = false;
        if (hadAny)
            InvalidateVisual();
    }

    internal void SnapSpectrumForPreview(ReadOnlySpan<float> bars)
    {
        int n = Math.Min(bars.Length, SpectrumBarCount);
        for (int i = 0; i < n; i++)
            _spectrumBars[i] = Math.Clamp(bars[i], 0f, 1f);
        _hasActiveSpectrum = n > 0;
        InvalidateVisual();
    }

    private void EnsureRenderCache(bool isDark, double topY, double bottomY)
    {
        if (_cachedGlowPen is not null &&
            _cachedIsDark == isDark &&
            Math.Abs(_cachedTopY - topY) < 0.5 &&
            Math.Abs(_cachedBottomY - bottomY) < 0.5)
        {
            return;
        }

        _cachedIsDark = isDark;
        _cachedTopY = topY;
        _cachedBottomY = bottomY;

        var colGlow = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.00),
                new GradientStop(Color.FromArgb(isDark ? (byte)0x18 : (byte)0x42, 0xFF, 0xFF, 0xFF), 0.34),
                new GradientStop(Color.FromArgb(isDark ? (byte)0x1E : (byte)0x52, 0xFF, 0xFF, 0xFF), 0.50),
                new GradientStop(Color.FromArgb(isDark ? (byte)0x14 : (byte)0x38, 0xFF, 0xFF, 0xFF), 0.68),
                new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.00)
            ]
        };
        colGlow.Freeze();
        _cachedColumnGlow = colGlow;

        const int dashCount = 22;
        byte railRgb = isDark ? (byte)0xC8 : (byte)0x6E;
        var railPens = new Pen[dashCount];
        for (int d = 0; d < dashCount; d++)
        {
            double t = (d + 0.5) / dashCount;
            double fade = Math.Clamp(1.0 - Math.Abs(0.5 - t) * 2.05, 0.0, 1.0);
            byte alpha = (byte)Math.Round(fade * (isDark ? 120 : 115));
            if (alpha < 6) continue;
            var b = new SolidColorBrush(Color.FromArgb(alpha, railRgb, railRgb, railRgb));
            b.Freeze();
            var p = new Pen(b, 1.15) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            p.Freeze();
            railPens[d] = p;
        }
        _cachedRailPens = railPens;

        // Symmetrical iOS 27 live frequency spectrum gradient centered around midY:
        // Electric blue at neutral centerline -> vivid cyan -> aqua-mint -> bright lime-mint tips on loud peaks.
        var spectrumBrush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, topY),
            EndPoint = new Point(0, bottomY),
            GradientStops =
            [
                new GradientStop(Color.FromRgb(0xB8, 0xF8, 0x5A), 0.00),
                new GradientStop(Color.FromRgb(0x4C, 0xF4, 0xB4), 0.16),
                new GradientStop(Color.FromRgb(0x14, 0xD6, 0xFF), 0.34),
                new GradientStop(isDark ? Color.FromRgb(0x0A, 0x84, 0xFF) : Color.FromRgb(0x00, 0x7A, 0xFF), 0.50),
                new GradientStop(Color.FromRgb(0x14, 0xD6, 0xFF), 0.66),
                new GradientStop(Color.FromRgb(0x4C, 0xF4, 0xB4), 0.84),
                new GradientStop(Color.FromRgb(0xB8, 0xF8, 0x5A), 1.00)
            ]
        };
        spectrumBrush.Freeze();
        _cachedSpectrumBrush = spectrumBrush;

        var curveBrush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, topY),
            EndPoint = new Point(0, bottomY),
            GradientStops =
            [
                new GradientStop(Color.FromRgb(0xFF, 0xA3, 0x00), 0.00),
                new GradientStop(Color.FromRgb(0xFC, 0xE6, 0x00), 0.25),
                new GradientStop(Color.FromRgb(0x38, 0xF5, 0xB5), 0.50),
                new GradientStop(Color.FromRgb(0x00, 0xE8, 0xFF), 0.75),
                new GradientStop(Color.FromRgb(0x00, 0x9C, 0xFF), 1.00)
            ]
        };
        curveBrush.Freeze();

        var glowBrush = curveBrush.Clone();
        glowBrush.Opacity = isDark ? 0.22 : 0.16;
        glowBrush.Freeze();

        var glowPen = new Pen(glowBrush, 9.5)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        glowPen.Freeze();
        _cachedGlowPen = glowPen;

        var cutoutBrush = new SolidColorBrush(isDark ? Color.FromArgb(0xCC, 0x16, 0x18, 0x1E) : Color.FromArgb(0xCC, 0xF4, 0xF6, 0xFA));
        cutoutBrush.Freeze();
        var cutoutPen = new Pen(cutoutBrush, 7.2)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        cutoutPen.Freeze();
        _cachedCurveCutoutPen = cutoutPen;

        var mainPen = new Pen(curveBrush, 4.2)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        mainPen.Freeze();
        _cachedMainPen = mainPen;

        Color ringCutColor = isDark ? Color.FromRgb(0x19, 0x1A, 0x20) : Color.FromRgb(0xF8, 0xF9, 0xFC);
        var rimB = new SolidColorBrush(ringCutColor);
        rimB.Freeze();
        var rimP = new Pen(rimB, 2.5);
        rimP.Freeze();
        _cachedNodeRimPen = rimP;
    }

    private (double TopY, double BottomY, double SpanY, double[] ColX) GetMetrics()
    {
        double w = ActualWidth > 40 ? ActualWidth : 340;
        double h = ActualHeight > 80 ? ActualHeight : 250;
        double topY = GraphTopPad;
        double bottomY = Math.Max(topY + 60, h - GraphBottomLabelArea);
        double spanY = bottomY - topY;
        double[] cols = [w * (1.0 / 6.0), w * 0.5, w * (5.0 / 6.0)];
        return (topY, bottomY, spanY, cols);
    }

    private static double ValueToY(double value0to100, double topY, double spanY) =>
        topY + (1.0 - Math.Clamp(value0to100, 0.0, 100.0) / 100.0) * spanY;

    private static int YToValue(double y, double topY, double spanY)
    {
        double f = 1.0 - (y - topY) / Math.Max(1.0, spanY);
        return Math.Clamp((int)Math.Round(f * 100.0), 0, 100);
    }

    /// <summary>
    /// Exact iOS 27 AirPods Equalizer 5-stop vertical color scale:
    /// 100 (top) Warm Orange -> 75 Gold -> 50 Mint-Turquoise -> 25 Cyan -> 0 Sky Blue.
    /// </summary>
    public static Color ColorFromBandValue(double value0to100)
    {
        // f = 0 at top (100), f = 1 at bottom (0)
        double f = 1.0 - Math.Clamp(value0to100, 0.0, 100.0) / 100.0;
        ReadOnlySpan<(double Pos, Color Col)> stops =
        [
            (0.00, Color.FromRgb(0xFF, 0xA3, 0x00)),
            (0.25, Color.FromRgb(0xFC, 0xE6, 0x00)),
            (0.50, Color.FromRgb(0x38, 0xF5, 0xB5)),
            (0.75, Color.FromRgb(0x00, 0xE8, 0xFF)),
            (1.00, Color.FromRgb(0x00, 0x9C, 0xFF))
        ];

        for (int i = 0; i < stops.Length - 1; i++)
        {
            if (f <= stops[i + 1].Pos)
            {
                double t = (f - stops[i].Pos) / (stops[i + 1].Pos - stops[i].Pos);
                return LerpColor(stops[i].Col, stops[i + 1].Col, t);
            }
        }
        return stops[^1].Col;
    }

    private static Color LerpColor(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 40 || h < 80) return;

        var (topY, bottomY, spanY, cols) = GetMetrics();
        double midY = topY + spanY * 0.5;

        bool isDark = ResolveIsDarkSurface();
        EnsureRenderCache(isDark, topY, bottomY);

        // 1. Soft vertical luminous column highlight (centered on MID or smoothly following active band)
        double colW = w / 3.0;
        double focusCenterX = cols[0] + _focusColumnSpring.Value * (cols[1] - cols[0]);
        dc.DrawRectangle(_cachedColumnGlow, null, new Rect(focusCenterX - colW * 0.44, topY - 12, colW * 0.88, spanY + 24));

        // 2. Vertical fading dashed rails at LOW / MID / HIGH columns
        int dashCount = _cachedRailPens!.Length;
        double railTop = topY - 8;
        double railSpan = spanY + 16;
        double dashStep = railSpan / dashCount;

        for (int c = 0; c < 3; c++)
        {
            double x = cols[c];
            for (int d = 0; d < dashCount; d++)
            {
                var pen = _cachedRailPens[d];
                if (pen is null) continue;
                double y0 = railTop + d * dashStep + 1.5;
                double y1 = y0 + Math.Max(3.0, dashStep - 4.2);
                dc.DrawLine(pen, new Point(x, y0), new Point(x, y1));
            }
        }

        // 3. Live iOS 27 mirrored frequency spectrum bars (seamlessly collapses to 48 blue baseline dots when silent)
        double lowVal = _bandSprings[0].Value;
        double midVal = _bandSprings[1].Value;
        double highVal = _bandSprings[2].Value;

        double barPadX = 4.0;
        double usableW = Math.Max(40.0, w - barPadX * 2.0);
        double stepX = usableW / (SpectrumBarCount - 1);
        double barW = Math.Clamp(stepX * 0.50, 2.5, 4.0);
        double barRadius = barW * 0.5;
        double maxHalfH = spanY * 0.47;

        for (int b = 0; b < SpectrumBarCount; b++)
        {
            double cx = barPadX + b * stepX;
            float amp = _spectrumBars[b];

            double halfH;
            if (amp <= 0.004f)
            {
                // Paused / silent state: exact iOS 27 horizontal row of blue dots along midY
                halfH = barRadius;
            }
            else
            {
                // Gently shape the live frequency bars by the user's current Low / Mid / High EQ spline
                double eqAtX = EvaluateCurveValueAtX(cx, cols, lowVal, midVal, highVal);
                double eqGain = 0.62 + 0.72 * (eqAtX / 100.0);
                double shaped = Math.Clamp(amp * eqGain, 0.0, 1.0);
                halfH = Math.Max(barRadius, shaped * maxHalfH);
            }

            var barRect = new Rect(cx - barRadius, midY - halfH, barW, halfH * 2.0);
            dc.DrawRoundedRectangle(_cachedSpectrumBrush, null, barRect, barRadius, barRadius);
        }

        // 4. Smooth Cubic Bézier Spline Curve across all 3 bands
        double yLow = ValueToY(lowVal, topY, spanY);
        double yMid = ValueToY(midVal, topY, spanY);
        double yHigh = ValueToY(highVal, topY, spanY);

        var fig = new PathFigure { StartPoint = new Point(0, yLow), IsClosed = false };
        fig.Segments.Add(new LineSegment(new Point(cols[0], yLow), true));

        double c1 = (cols[0] + cols[1]) * 0.5;
        fig.Segments.Add(new BezierSegment(
            new Point(c1, yLow),
            new Point(c1, yMid),
            new Point(cols[1], yMid),
            true));

        double c2 = (cols[1] + cols[2]) * 0.5;
        fig.Segments.Add(new BezierSegment(
            new Point(c2, yMid),
            new Point(c2, yHigh),
            new Point(cols[2], yHigh),
            true));

        fig.Segments.Add(new LineSegment(new Point(w, yHigh), true));

        var curveGeo = new PathGeometry([fig]);

        // Soft luminous ambient glow + crisp contrast cutout over spectrum + main spline curve
        dc.DrawGeometry(null, _cachedGlowPen, curveGeo);
        if (_hasActiveSpectrum)
            dc.DrawGeometry(null, _cachedCurveCutoutPen, curveGeo);
        dc.DrawGeometry(null, _cachedMainPen, curveGeo);

        // 5. Three draggable circular nodes + Liquid Glass expansion ring when hovered/dragged
        double[] nodeYs = [yLow, yMid, yHigh];
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        for (int i = 0; i < 3; i++)
        {
            Point center = new(cols[i], nodeYs[i]);
            Color nodeCol = ColorFromBandValue(_bandSprings[i].Value);
            double halo = Math.Clamp(_haloSprings[i].Value, 0.0, 1.0);

            if (halo > 0.02)
            {
                double haloRadius = 15.0 + halo * 17.0;
                var haloFill = new SolidColorBrush(Color.FromArgb((byte)(halo * (isDark ? 36 : 48)), 255, 255, 255));
                var haloStroke = new Pen(new SolidColorBrush(Color.FromArgb((byte)(halo * 175), nodeCol.R, nodeCol.G, nodeCol.B)), 1.5);
                dc.DrawEllipse(haloFill, haloStroke, center, haloRadius, haloRadius);
            }

            // Crisp dark/surface ring around colored dot (matching iOS 27 node cutout)
            var nodeFill = new SolidColorBrush(nodeCol);
            double r = NodeRadius + halo * 1.4;
            dc.DrawEllipse(nodeFill, _cachedNodeRimPen, center, r, r);

            // Live relative offset readout badge above column while dragging
            if (_draggedBand == i)
            {
                int delta = _logicalValues[i] - CustomEqSettings.NeutralValue;
                string badgeText = delta > 0 ? $"+{delta}" : delta.ToString(CultureInfo.InvariantCulture);
                var badgeFt = new FormattedText(
                    badgeText,
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    CachedLabelTypeface,
                    11.5,
                    nodeFill,
                    dpi);

                double pillW = Math.Max(34, badgeFt.Width + 14);
                double pillH = 20;
                double pillY = Math.Max(0, topY - 22);
                var pillRect = new Rect(cols[i] - pillW / 2.0, pillY, pillW, pillH);
                dc.DrawRoundedRectangle(
                    new SolidColorBrush(isDark ? Color.FromArgb(0xB8, 0x16, 0x17, 0x1D) : Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF)),
                    new Pen(new SolidColorBrush(Color.FromArgb(0x55, nodeCol.R, nodeCol.G, nodeCol.B)), 0.9),
                    pillRect, 10, 10);
                dc.DrawText(badgeFt, new Point(cols[i] - badgeFt.Width / 2.0, pillY + (pillH - badgeFt.Height) / 2.0));
            }
        }

        // 6. Uppercase band labels underneath (LOW / MID / HIGH)
        var labelBrush = (Brush?)Application.Current.TryFindResource("TertiaryTextBrush")
            ?? new SolidColorBrush(Color.FromRgb(0x78, 0x78, 0x80));
        var activeLabelBrush = (Brush?)Application.Current.TryFindResource("PrimaryTextBrush")
            ?? Brushes.White;

        for (int i = 0; i < 3; i++)
        {
            bool highlighted = _draggedBand == i || _hoveredBand == i;
            var ft = new FormattedText(
                _labels[i],
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                CachedLabelTypeface,
                11.5,
                highlighted ? activeLabelBrush : labelBrush,
                dpi);
            dc.DrawText(ft, new Point(cols[i] - ft.Width / 2.0, bottomY + 15.0));
        }
    }

    private static double EvaluateCurveValueAtX(double x, double[] cols, double lowVal, double midVal, double highVal)
    {
        if (x <= cols[0]) return lowVal;
        if (x >= cols[2]) return highVal;
        if (x <= cols[1])
        {
            double t = (x - cols[0]) / Math.Max(1.0, cols[1] - cols[0]);
            double smooth = t * t * (3.0 - 2.0 * t);
            return lowVal + (midVal - lowVal) * smooth;
        }
        else
        {
            double t = (x - cols[1]) / Math.Max(1.0, cols[2] - cols[1]);
            double smooth = t * t * (3.0 - 2.0 * t);
            return midVal + (highVal - midVal) * smooth;
        }
    }

    private static bool ResolveIsDarkSurface()
    {
        if (Application.Current.TryFindResource("PrimaryTextBrush") is SolidColorBrush scb)
            return scb.Color.R > 160;
        return true;
    }

    private int HitTestColumn(Point pt)
    {
        var (topY, bottomY, spanY, cols) = GetMetrics();
        int best = -1;
        double bestDist = double.MaxValue;

        // First prefer direct circular hit on a node
        for (int i = 0; i < 3; i++)
        {
            double ny = ValueToY(_bandSprings[i].Value, topY, spanY);
            double dist = double.Hypot(pt.X - cols[i], pt.Y - ny);
            if (dist <= HitRadius && dist < bestDist)
            {
                bestDist = dist;
                best = i;
            }
        }
        if (best >= 0) return best;

        // Otherwise map horizontally into one of the 3 band thirds inside graph vertical area
        if (pt.Y >= topY - 18 && pt.Y <= bottomY + 14 && ActualWidth > 10)
        {
            int idx = (int)Math.Floor((pt.X / ActualWidth) * 3.0);
            return Math.Clamp(idx, 0, 2);
        }

        return -1;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!_isInteractive) return;

        Point pt = e.GetPosition(this);
        int col = HitTestColumn(pt);
        if (col < 0) return;

        // Double-click any band resets that single band smoothly back to neutral 50
        if (e.ClickCount >= 2)
        {
            ApplyBandValue(col, CustomEqSettings.NeutralValue, immediateSnap: false, sendNow: true);
            e.Handled = true;
            return;
        }

        _draggedBand = col;
        _focusColumnSpring.SetTarget(col);
        _haloSprings[col].SetTarget(1.0);
        CaptureMouse();

        var (topY, _, spanY, _) = GetMetrics();
        int val = YToValue(pt.Y, topY, spanY);
        ApplyBandValue(col, val, immediateSnap: false, sendNow: false);
        _throttleTimer.Start();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_isInteractive) return;

        Point pt = e.GetPosition(this);
        if (_draggedBand >= 0)
        {
            var (topY, _, spanY, _) = GetMetrics();
            int val = YToValue(pt.Y, topY, spanY);
            ApplyBandValue(_draggedBand, val, immediateSnap: true, sendNow: false);
            return;
        }

        int hover = HitTestColumn(pt);
        if (hover != _hoveredBand)
        {
            if (_hoveredBand >= 0) _haloSprings[_hoveredBand].SetTarget(0.0);
            _hoveredBand = hover;
            if (_hoveredBand >= 0)
            {
                _haloSprings[_hoveredBand].SetTarget(0.38);
                _focusColumnSpring.SetTarget(_hoveredBand);
            }
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        EndDrag();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndDrag();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_draggedBand < 0 && _hoveredBand >= 0)
        {
            _haloSprings[_hoveredBand].SetTarget(0.0);
            _hoveredBand = -1;
            InvalidateVisual();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!_isInteractive) return;

        Point pt = e.GetPosition(this);
        int col = HitTestColumn(pt);
        if (col < 0) return;

        int step = e.Delta > 0 ? 3 : -3;
        _focusColumnSpring.SetTarget(col);
        ApplyBandValue(col, _logicalValues[col] + step, immediateSnap: false, sendNow: true);
        e.Handled = true;
    }

    private void EndDrag()
    {
        if (_draggedBand < 0) return;
        int released = _draggedBand;
        _draggedBand = -1;
        _throttleTimer.Stop();
        _haloSprings[released].SetTarget(0.0);
        if (IsMouseCaptured) ReleaseMouseCapture();
        FlushPendingLiveWrite(force: true);
        InvalidateVisual();
    }

    private void ApplyBandValue(int bandIndex, int value, bool immediateSnap, bool sendNow)
    {
        int clamped = Math.Clamp(value, CustomEqSettings.MinBandValue, CustomEqSettings.MaxBandValue);
        bool changed = _logicalValues[bandIndex] != clamped;
        _logicalValues[bandIndex] = clamped;

        if (immediateSnap || SpringScheduler.ShouldReduceMotion)
            _bandSprings[bandIndex].SnapTo(clamped);
        else
            _bandSprings[bandIndex].SetTarget(clamped);

        if (changed)
            _hasPendingSend = true;

        if (sendNow)
            FlushPendingLiveWrite();

        InvalidateVisual();
    }

    private void FlushPendingLiveWrite(bool force = false)
    {
        if (!_hasPendingSend && !force) return;

        bool differsFromLastSent =
            _logicalValues[0] != _lastSentValues[0] ||
            _logicalValues[1] != _lastSentValues[1] ||
            _logicalValues[2] != _lastSentValues[2];

        _hasPendingSend = false;
        if (!differsFromLastSent) return;

        _lastSentValues[0] = _logicalValues[0];
        _lastSentValues[1] = _logicalValues[1];
        _lastSentValues[2] = _logicalValues[2];

        BandsChanged?.Invoke(this, (_logicalValues[0], _logicalValues[1], _logicalValues[2]));
    }
}

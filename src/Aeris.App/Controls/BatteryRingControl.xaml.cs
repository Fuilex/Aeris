using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aeris.App.Motion;

namespace Aeris.App.Controls;

/// <summary>
/// Authentic iOS 26 Batteries Widget ring:
/// - Clean open interior (no opaque circular disc)
/// - Bold 5.2 DIP track & rounded-cap progress arc
/// - 12-o'clock gap + crisp white Apple lightning bolt straddling the top edge when charging
/// - True 1% precision display with smooth 60–240 Hz spring sweep
/// </summary>
public partial class BatteryRingControl : UserControl
{
    private const double ChargingTopGapHalfDeg = 18.0; // ±18° clean cutout at 12 o'clock around bolt

    private readonly SpringValue _sweepSpring;
    private double _ringSize = 62;
    private double _strokeThickness = 5.2;
    private bool _isCharging;
    private string? _loadedImagePath;

    public BatteryRingControl()
    {
        InitializeComponent();
        _sweepSpring = new SpringValue(0, dampingRatio: 0.94, response: 0.38)
        {
            Updated = (val, _) => DrawRings(val)
        };
        Loaded += (_, _) => DrawRings(_sweepSpring.Value);
    }

    public void SetRingSize(double size, double iconSize, double strokeThickness)
    {
        _ringSize = size;
        _strokeThickness = Math.Max(4.6, strokeThickness);
        RingContainer.Width = size;
        RingContainer.Height = size;
        ComponentImage.Width = iconSize;
        ComponentImage.Height = iconSize;
        TrackArc.StrokeThickness = _strokeThickness;
        ProgressArc.StrokeThickness = _strokeThickness;
        Width = Math.Max(94, size + 30);
        DrawRings(_sweepSpring.Value);
    }

    public void Update(
        int? percent,
        bool isCharging,
        string caption,
        string? imagePath,
        string? lastKnownTimestamp = null)
    {
        CaptionText.Text = caption;
        bool chargingChanged = _isCharging != isCharging;
        _isCharging = isCharging;
        ChargingBolt.Visibility = isCharging ? Visibility.Visible : Visibility.Collapsed;

        if (!string.Equals(imagePath, _loadedImagePath, StringComparison.OrdinalIgnoreCase))
        {
            _loadedImagePath = imagePath;
            if (!string.IsNullOrEmpty(imagePath) && System.IO.File.Exists(imagePath))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(imagePath, UriKind.Absolute);
                bmp.DecodePixelWidth = 128;
                bmp.EndInit();
                bmp.Freeze();
                ComponentImage.Source = bmp;
            }
            else
            {
                ComponentImage.Source = null;
            }
        }

        if (percent.HasValue)
        {
            int clamped = Math.Clamp(percent.Value, 0, 100);
            PercentText.Text = $"{clamped}%";
            PercentText.Opacity = string.IsNullOrEmpty(lastKnownTimestamp) ? 1.0 : 0.72;
            ComponentImage.Opacity = 1.0;
            TrackArc.Opacity = 1.0;

            ProgressArc.Stroke = ResolveBatteryBrush(clamped, isCharging);

            if (SpringScheduler.ShouldReduceMotion)
                _sweepSpring.SnapTo(clamped);
            else
                _sweepSpring.SetTarget(clamped);
        }
        else
        {
            PercentText.Text = "—";
            PercentText.Opacity = 0.50;
            ComponentImage.Opacity = 0.42;
            TrackArc.Opacity = 0.65;
            _sweepSpring.SetTarget(0);
        }

        if (chargingChanged || _sweepSpring.IsSettled)
        {
            DrawRings(_sweepSpring.Value);
        }

        if (!string.IsNullOrEmpty(lastKnownTimestamp))
        {
            StaleTimeText.Text = lastKnownTimestamp;
            StaleTimeText.Visibility = Visibility.Visible;
        }
        else
        {
            StaleTimeText.Visibility = Visibility.Collapsed;
        }
    }

    private static Brush ResolveBatteryBrush(int percent, bool isCharging)
    {
        if (isCharging)
            return (Brush)Application.Current.Resources["BatteryGreenBrush"];
        // Exact iOS 26 Batteries widget rule: <= 20% turns Apple Red (matching 18% red, 26% green reference)
        if (percent <= 20)
            return (Brush)Application.Current.Resources["BatteryRedBrush"];
        return (Brush)Application.Current.Resources["BatteryGreenBrush"];
    }

    private void DrawRings(double percent)
    {
        double half = _ringSize / 2.0;
        double radius = Math.Max(4.0, half - (_strokeThickness / 2.0));

        // 1. Background track arc: full 360° normally, or open 12-o'clock cutout when charging
        if (_isCharging)
        {
            double trackStartDeg = -90.0 + ChargingTopGapHalfDeg;
            double trackSweepDeg = 360.0 - ChargingTopGapHalfDeg * 2.0;
            TrackArc.Data = BuildArcGeometry(half, radius, trackStartDeg, trackSweepDeg);
        }
        else
        {
            TrackArc.Data = BuildArcGeometry(half, radius, -90.0, 359.95);
        }

        // 2. Active battery level arc
        double clamped = Math.Clamp(percent, 0.0, 100.0);
        if (clamped <= 0.4)
        {
            ProgressArc.Data = null;
            return;
        }

        if (_isCharging)
        {
            double usableSpan = 360.0 - ChargingTopGapHalfDeg * 2.0;
            double startDeg = -90.0 + ChargingTopGapHalfDeg;
            double sweepDeg = Math.Max(1.0, (clamped / 100.0) * usableSpan);
            ProgressArc.Data = BuildArcGeometry(half, radius, startDeg, sweepDeg);
        }
        else
        {
            double sweepDeg = clamped >= 99.9 ? 359.95 : (clamped / 100.0) * 360.0;
            ProgressArc.Data = BuildArcGeometry(half, radius, -90.0, sweepDeg);
        }
    }

    private static PathGeometry BuildArcGeometry(double center, double radius, double startDeg, double sweepDeg)
    {
        double startRad = startDeg * Math.PI / 180.0;
        double endRad = (startDeg + sweepDeg) * Math.PI / 180.0;

        Point startPt = new(center + radius * Math.Cos(startRad), center + radius * Math.Sin(startRad));
        Point endPt = new(center + radius * Math.Cos(endRad), center + radius * Math.Sin(endRad));

        var fig = new PathFigure { StartPoint = startPt, IsClosed = false };
        fig.Segments.Add(new ArcSegment
        {
            Point = endPt,
            Size = new Size(radius, radius),
            IsLargeArc = sweepDeg > 180.0,
            SweepDirection = SweepDirection.Clockwise
        });

        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        return geo;
    }
}

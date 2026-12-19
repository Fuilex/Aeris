using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aeris.App.Motion;

namespace Aeris.App.Controls;

public partial class BatteryRingControl : UserControl
{
    private readonly SpringValue _sweepSpring;
    private double _ringSize = 60;
    private double _strokeThickness = 3.8;
    private string? _loadedImagePath;

    public BatteryRingControl()
    {
        InitializeComponent();
        _sweepSpring = new SpringValue(0, dampingRatio: 0.94, response: 0.42)
        {
            Updated = (val, _) => DrawArc(val)
        };
    }

    public void SetRingSize(double size, double iconSize, double strokeThickness)
    {
        _ringSize = size;
        _strokeThickness = strokeThickness;
        RingContainer.Width = size;
        RingContainer.Height = size;
        GlassPlate.CornerRadius = new CornerRadius(size / 2.0);
        ComponentImage.Width = iconSize;
        ComponentImage.Height = iconSize;
        ProgressArc.StrokeThickness = strokeThickness;
        TrackEllipse.StrokeThickness = strokeThickness;
        Width = Math.Max(92, size + 30);
        DrawArc(_sweepSpring.Value);
    }

    public void Update(
        int? percent,
        bool isCharging,
        string caption,
        string? imagePath,
        string? lastKnownTimestamp = null)
    {
        CaptionText.Text = caption;
        ChargingBadge.Visibility = isCharging ? Visibility.Visible : Visibility.Collapsed;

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

            Brush colorBrush = ResolveBatteryBrush(clamped, isCharging);
            ProgressArc.Stroke = colorBrush;
            ChargingBadge.Background = colorBrush;

            if (SpringScheduler.ShouldReduceMotion)
                _sweepSpring.SnapTo(clamped);
            else
                _sweepSpring.SetTarget(clamped);
        }
        else
        {
            PercentText.Text = "—";
            PercentText.Opacity = 0.55;
            ComponentImage.Opacity = 0.55;
            _sweepSpring.SetTarget(0);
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

    private Brush ResolveBatteryBrush(int percent, bool isCharging)
    {
        if (isCharging)
            return (Brush)Application.Current.Resources["BatteryGreenBrush"];
        if (percent <= 10)
            return (Brush)Application.Current.Resources["BatteryRedBrush"];
        if (percent <= 20)
            return (Brush)Application.Current.Resources["BatteryAmberBrush"];
        return (Brush)Application.Current.Resources["BatteryGreenBrush"];
    }

    private void DrawArc(double percent)
    {
        double clamped = Math.Clamp(percent, 0, 100);
        if (clamped <= 0.4)
        {
            ProgressArc.Data = null;
            return;
        }

        double half = _ringSize / 2.0;
        double radius = half - (_strokeThickness / 2.0);
        double angleDeg = clamped >= 99.9 ? 359.95 : (clamped / 100.0) * 360.0;
        double startRad = -Math.PI / 2.0;
        double endRad = startRad + (angleDeg * Math.PI / 180.0);

        Point startPt = new(half + radius * Math.Cos(startRad), half + radius * Math.Sin(startRad));
        Point endPt = new(half + radius * Math.Cos(endRad), half + radius * Math.Sin(endRad));

        var fig = new PathFigure { StartPoint = startPt, IsClosed = false };
        fig.Segments.Add(new ArcSegment
        {
            Point = endPt,
            Size = new Size(radius, radius),
            IsLargeArc = angleDeg > 180.0,
            SweepDirection = SweepDirection.Clockwise
        });

        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        ProgressArc.Data = geo;
    }
}

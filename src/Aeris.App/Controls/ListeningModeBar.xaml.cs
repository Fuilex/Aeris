using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.Core.Models;
using Aeris.Core.Services;

namespace Aeris.App.Controls;

public partial class ListeningModeBar : UserControl
{
    private sealed class SegmentView
    {
        public required ListeningMode Mode { get; init; }
        public required Border HitSurface { get; init; }
        public required System.Windows.Shapes.Path IconPath { get; init; }
        public required TextBlock LabelBlock { get; init; }
        public required ScaleTransform IconScale { get; init; }
        public required SpringValue PressSpring { get; init; }
        public double Weight { get; init; } = 1.0;
    }

    private readonly List<SegmentView> _segments = new();
    private readonly SpringValue _capsuleX;
    private readonly SpringValue _capsuleW;
    private readonly SpringValue _capsuleOpacity;

    private IReadOnlyList<ListeningMode> _currentModes = [];
    private ListeningMode? _activeMode;
    private bool _isInteractive = true;
    private DeviceAssetManager? _assetManager;

    public event EventHandler<ListeningMode>? ModeClicked;

    public ListeningModeBar()
    {
        InitializeComponent();

        // Apple-calibrated spring: slight organic liquid response, zero distracting oscillation
        _capsuleX = new SpringValue(0, dampingRatio: 0.80, response: 0.29)
        {
            Updated = (x, vx) =>
            {
                CapsuleTranslate.X = x;
                if (!SpringScheduler.ShouldReduceMotion)
                {
                    // Subtle liquid horizontal stretch proportional to live transit velocity!
                    double stretch = Math.Min(Math.Abs(vx) * 0.000085, 0.085);
                    CapsuleScale.ScaleX = 1.0 + stretch;
                    CapsuleScale.ScaleY = 1.0 - (stretch * 0.35);
                }
            },
            Settled = () =>
            {
                CapsuleScale.ScaleX = 1.0;
                CapsuleScale.ScaleY = 1.0;
            }
        };

        _capsuleW = new SpringValue(92, dampingRatio: 0.86, response: 0.28)
        {
            Updated = (w, _) => ActiveCapsule.Width = Math.Max(44, w)
        };

        _capsuleOpacity = new SpringValue(0, dampingRatio: 1.0, response: 0.18)
        {
            Updated = (o, _) => ActiveCapsule.Opacity = Math.Clamp(o, 0, 1)
        };

        TrackInner.SizeChanged += (_, _) => PositionCapsuleForActive(animate: false);
    }

    public void SetAssetManager(DeviceAssetManager assetManager) => _assetManager = assetManager;

    public void Configure(
        IReadOnlyList<ListeningMode> modes,
        ListeningMode? activeMode,
        bool isInteractive,
        bool showLabelsUpdateOnly = false)
    {
        _isInteractive = isInteractive;
        PillTrack.Opacity = isInteractive ? 1.0 : 0.72;

        bool structureChanged = !modes.SequenceEqual(_currentModes);
        if (structureChanged)
        {
            _currentModes = modes.ToList();
            RebuildSegments();
        }
        else if (showLabelsUpdateOnly)
        {
            foreach (var seg in _segments)
                seg.LabelBlock.Text = Loc.Current.FormatModeLabel(seg.Mode);
        }

        _activeMode = activeMode;
        UpdateSegmentVisualStates();
        if (!structureChanged && TrackInner.ActualWidth >= 20)
            PositionCapsuleForActive(animate: true);
        else
            Dispatcher.BeginInvoke(() => PositionCapsuleForActive(animate: !structureChanged), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void RefreshTheme()
    {
        UpdateSegmentVisualStates();
    }

    public void RefreshLocalization()
    {
        foreach (var seg in _segments)
            seg.LabelBlock.Text = Loc.Current.FormatModeLabel(seg.Mode);
    }

    private void RebuildSegments()
    {
        SegmentsGrid.Children.Clear();
        SegmentsGrid.ColumnDefinitions.Clear();
        LabelsGrid.Children.Clear();
        LabelsGrid.ColumnDefinitions.Clear();
        _segments.Clear();

        if (_currentModes.Count == 0) return;

        for (int i = 0; i < _currentModes.Count; i++)
        {
            var mode = _currentModes[i];
            double weight = GetColumnWeight(mode, _currentModes.Count);

            SegmentsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
            LabelsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });

            var iconScale = new ScaleTransform(1.0, 1.0);
            var pressSpring = new SpringValue(1.0, dampingRatio: 0.76, response: 0.22)
            {
                Updated = (val, _) =>
                {
                    iconScale.ScaleX = val;
                    iconScale.ScaleY = val;
                }
            };

            var iconPath = new System.Windows.Shapes.Path
            {
                Data = LoadModeGeometry(mode),
                Width = 27,
                Height = 27,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = iconScale
            };

            var hit = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(24),
                Cursor = Cursors.Hand,
                Child = iconPath
            };

            var capturedMode = mode;
            hit.PreviewMouseLeftButtonDown += (_, _) =>
            {
                if (!SpringScheduler.ShouldReduceMotion)
                {
                    pressSpring.Configure(0.92, 0.12);
                    pressSpring.SetTarget(0.88);
                }
            };
            hit.PreviewMouseLeftButtonUp += (_, _) =>
            {
                if (!SpringScheduler.ShouldReduceMotion)
                {
                    pressSpring.Configure(0.72, 0.24);
                    pressSpring.SetTarget(1.0);
                }
                ModeClicked?.Invoke(this, capturedMode);
            };
            hit.MouseLeave += (_, _) =>
            {
                if (!SpringScheduler.ShouldReduceMotion)
                    pressSpring.SetTarget(1.0);
            };

            Grid.SetColumn(hit, i);
            SegmentsGrid.Children.Add(hit);

            var label = new TextBlock
            {
                Text = Loc.Current.FormatModeLabel(mode),
                FontFamily = (FontFamily)Application.Current.Resources["AerisTextFont"],
                FontSize = _currentModes.Count >= 4 ? 11.0 : 12.0,
                FontWeight = FontWeights.Medium,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Cursor = Cursors.Hand,
                Margin = new Thickness(1, 0, 1, 0)
            };
            label.MouseLeftButtonUp += (_, _) => ModeClicked?.Invoke(this, capturedMode);
            Grid.SetColumn(label, i);
            LabelsGrid.Children.Add(label);

            _segments.Add(new SegmentView
            {
                Mode = mode,
                HitSurface = hit,
                IconPath = iconPath,
                LabelBlock = label,
                IconScale = iconScale,
                PressSpring = pressSpring,
                Weight = weight
            });
        }
    }

    private static double GetColumnWeight(ListeningMode mode, int totalCount)
    {
        if (totalCount <= 3) return 1.0;
        // Balanced column weights so Russian labels never clip or crowd ("Выкл.", "Прозрачность", "Адаптивный", "Шумоподавление")
        return mode switch
        {
            ListeningMode.Off => 0.78,
            ListeningMode.Transparency => 1.08,
            ListeningMode.Adaptive => 0.98,
            ListeningMode.NoiseCancellation => 1.24,
            _ => 1.0
        };
    }

    private void UpdateSegmentVisualStates()
    {
        var activeIconBrush = (Brush)Application.Current.Resources["ModeActiveIconBrush"];
        var inactiveIconBrush = (Brush)Application.Current.Resources["ModeInactiveIconBrush"];
        var primaryText = (Brush)Application.Current.Resources["PrimaryTextBrush"];
        var secondaryText = (Brush)Application.Current.Resources["SecondaryTextBrush"];

        foreach (var seg in _segments)
        {
            bool isActive = _activeMode.HasValue && seg.Mode == _activeMode.Value;
            seg.IconPath.Fill = isActive ? activeIconBrush : inactiveIconBrush;
            seg.LabelBlock.Foreground = isActive ? primaryText : secondaryText;
            seg.LabelBlock.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium;
            seg.HitSurface.Cursor = _isInteractive ? Cursors.Hand : Cursors.Arrow;
            seg.LabelBlock.Cursor = _isInteractive ? Cursors.Hand : Cursors.Arrow;
        }
    }

    private void PositionCapsuleForActive(bool animate)
    {
        if (!_activeMode.HasValue || _segments.Count == 0 || TrackInner.ActualWidth < 20)
        {
            if (animate && !SpringScheduler.ShouldReduceMotion)
                _capsuleOpacity.SetTarget(0);
            else
                _capsuleOpacity.SnapTo(0);
            return;
        }

        int idx = _segments.FindIndex(s => s.Mode == _activeMode.Value);
        if (idx < 0)
        {
            _capsuleOpacity.SetTarget(0);
            return;
        }

        var targetHit = _segments[idx].HitSurface;
        if (targetHit.ActualWidth < 10) return;

        Point rel = targetHit.TransformToAncestor(TrackInner).Transform(new Point(0, 0));
        double targetX = rel.X;
        double targetW = targetHit.ActualWidth;

        // First appearance: snap position to avoid sliding in from X=0
        if (_capsuleOpacity.Value < 0.05 || !animate || SpringScheduler.ShouldReduceMotion)
        {
            _capsuleX.SnapTo(targetX);
            _capsuleW.SnapTo(targetW);
            if (!SpringScheduler.ShouldReduceMotion && animate)
                _capsuleOpacity.SetTarget(1.0);
            else
                _capsuleOpacity.SnapTo(1.0);
            return;
        }

        // Interruptible live-velocity handoff: never resets or queues on 10 rapid clicks!
        _capsuleX.SetTarget(targetX);
        _capsuleW.SetTarget(targetW);
        _capsuleOpacity.SetTarget(1.0);
    }

    private Geometry LoadModeGeometry(ListeningMode mode)
    {
        // Check for user-supplied custom SVG override first (no recompilation required)
        string? customSvg = _assetManager?.GetCustomModeIconSvgPath(mode);
        if (customSvg is not null && File.Exists(customSvg))
        {
            try
            {
                string svg = File.ReadAllText(customSvg);
                var matches = Regex.Matches(svg, "d\\s*=\\s*\"([^\"]+)\"");
                if (matches.Count > 0)
                {
                    var group = new GeometryGroup { FillRule = FillRule.Nonzero };
                    foreach (Match m in matches)
                    {
                        group.Children.Add(Geometry.Parse(m.Groups[1].Value));
                    }
                    group.Freeze();
                    return group;
                }
            }
            catch
            {
                // Fall back gracefully to bundled Apple-style vector geometry
            }
        }

        string key = mode switch
        {
            ListeningMode.Off => "IconModeOff",
            ListeningMode.Transparency => "IconModeTransparency",
            ListeningMode.Adaptive => "IconModeAdaptive",
            ListeningMode.NoiseCancellation => "IconModeAnc",
            _ => "IconModeOff"
        };
        return (Geometry)Application.Current.Resources[key];
    }
}

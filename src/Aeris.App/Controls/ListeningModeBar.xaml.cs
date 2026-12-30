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
    public readonly struct CapsuleGlassState
    {
        public Rect TrackRect { get; init; }
        public Rect CapsuleRect { get; init; }
        public float StretchX { get; init; }
        public float SquashY { get; init; }
        public float Opacity { get; init; }
        public float PressDepth { get; init; }
        public float TrackOpacity { get; init; }
        public bool HasCapsule { get; init; }
    }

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
    // Independent leading-edge & trailing-edge springs for authentic Apple Liquid Glass elastic stretch!
    private readonly SpringValue _leftEdge;
    private readonly SpringValue _rightEdge;
    private readonly SpringValue _capsuleOpacity;
    private readonly SpringValue _pressDepthSpring;

    private double _targetWidth = 92.0;
    private IReadOnlyList<ListeningMode> _currentModes = [];
    private ListeningMode? _activeMode;
    private bool _isInteractive = true;
    private bool _hardwareGlassActive;
    private DeviceAssetManager? _assetManager;

    public event EventHandler<ListeningMode>? ModeClicked;
    public event EventHandler? VisualStateChanged;

    public bool IsAnimating =>
        !_leftEdge.IsSettled ||
        !_rightEdge.IsSettled ||
        !_capsuleOpacity.IsSettled ||
        !_pressDepthSpring.IsSettled ||
        _segments.Any(s => !s.PressSpring.IsSettled);

    public ListeningModeBar()
    {
        InitializeComponent();

        _leftEdge = new SpringValue(0, dampingRatio: 0.86, response: 0.30)
        {
            Updated = (_, _) => UpdateCapsuleVisuals(),
            Settled = UpdateCapsuleVisuals
        };

        _rightEdge = new SpringValue(92, dampingRatio: 0.86, response: 0.30)
        {
            Updated = (_, _) => UpdateCapsuleVisuals(),
            Settled = UpdateCapsuleVisuals
        };

        _capsuleOpacity = new SpringValue(0, dampingRatio: 1.0, response: 0.18)
        {
            Updated = (o, _) =>
            {
                ActiveCapsule.Opacity = _hardwareGlassActive ? 0.0 : Math.Clamp(o, 0, 1);
                VisualStateChanged?.Invoke(this, EventArgs.Empty);
            }
        };

        _pressDepthSpring = new SpringValue(0, dampingRatio: 0.84, response: 0.22)
        {
            Updated = (_, _) => UpdateCapsuleVisuals(),
            Settled = UpdateCapsuleVisuals
        };

        TrackInner.SizeChanged += (_, _) => PositionCapsuleForActive(animate: false);
        SegmentsGrid.SizeChanged += (_, _) => PositionCapsuleForActive(animate: false);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) PositionCapsuleForActive(animate: false);
        };
    }

    public void SetHardwareGlassActive(bool active)
    {
        if (_hardwareGlassActive == active) return;
        _hardwareGlassActive = active;

        if (active)
        {
            PillTrack.Background = Brushes.Transparent;
            PillTrack.BorderBrush = Brushes.Transparent;
            ActiveCapsule.Opacity = 0;
            FallbackGloss.Visibility = Visibility.Collapsed;
        }
        else
        {
            PillTrack.SetResourceReference(Border.BackgroundProperty, "ModeTrackBrush");
            PillTrack.SetResourceReference(Border.BorderBrushProperty, "ModeTrackRimBrush");
            ActiveCapsule.Opacity = Math.Clamp(_capsuleOpacity.Value, 0, 1);
            FallbackGloss.Visibility = Visibility.Visible;
        }
        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Computes live elastic capsule & track geometry in the coordinate space of <paramref name="viewportRoot"/>
    /// for zero-allocation GPU SDF rendering.
    /// </summary>
    public bool TryGetGlassState(Visual viewportRoot, out CapsuleGlassState state)
    {
        state = default;
        if (!IsVisible || PillTrack.ActualWidth < 20 || TrackInner.ActualWidth < 20)
            return false;

        // Self-heal if active mode is known but capsule was never positioned or faded out during a layout/visibility race
        if (_activeMode.HasValue && _segments.Count > 0 &&
            (_capsuleOpacity.Target < 0.5 || _capsuleOpacity.Value < 0.05 || _targetWidth < 10 || (_rightEdge.Value - _leftEdge.Value) < 20))
        {
            PositionCapsuleForActive(animate: false);
        }

        try
        {
            Point trackOrigin = PillTrack.TransformToAncestor(viewportRoot).Transform(new Point(0, 0));
            Point innerOrigin = TrackInner.TransformToAncestor(viewportRoot).Transform(new Point(0, 0));

            ComputeElasticCapsule(out double x, out double w, out float stretchX, out float squashY, out float pressDepth);

            // Vertical compression & press scale applied cleanly in GPU SDF space
            double baseH = Math.Max(36.0, TrackInner.ActualHeight);
            double pressScale = 1.0 - pressDepth * 0.032; // Press Scale 0.968
            double effW = w * pressScale;
            double effH = baseH * squashY * pressScale;
            double effX = innerOrigin.X + x + (w - effW) * 0.5;
            double effY = innerOrigin.Y + (baseH - effH) * 0.5;

            state = new CapsuleGlassState
            {
                TrackRect = new Rect(trackOrigin.X, trackOrigin.Y, PillTrack.ActualWidth, PillTrack.ActualHeight),
                CapsuleRect = new Rect(effX, effY, Math.Max(36.0, effW), Math.Max(30.0, effH)),
                StretchX = stretchX,
                SquashY = squashY,
                Opacity = (float)Math.Clamp(_capsuleOpacity.Value, 0.0, 1.0),
                PressDepth = pressDepth,
                TrackOpacity = _isInteractive ? 1.0f : 0.72f,
                HasCapsule = _capsuleOpacity.Value > 0.01
            };
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Smoothly glides the capsule back to the hardware-confirmed mode if a Bluetooth command was rejected.
    /// </summary>
    public void RollbackToMode(ListeningMode? confirmedMode)
    {
        _activeMode = confirmedMode;
        UpdateSegmentVisualStates();
        PositionCapsuleForActive(animate: true, isRollback: true);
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
                    _pressDepthSpring.Configure(0.92, 0.11);
                    _pressDepthSpring.SetTarget(1.0);
                }
            };
            hit.PreviewMouseLeftButtonUp += (_, _) =>
            {
                if (!SpringScheduler.ShouldReduceMotion)
                {
                    pressSpring.Configure(0.72, 0.24);
                    pressSpring.SetTarget(1.0);
                    _pressDepthSpring.Configure(0.84, 0.26);
                    _pressDepthSpring.SetTarget(0.0);
                }
                ModeClicked?.Invoke(this, capturedMode);
            };
            hit.MouseLeave += (_, _) =>
            {
                if (!SpringScheduler.ShouldReduceMotion)
                {
                    pressSpring.SetTarget(1.0);
                    _pressDepthSpring.SetTarget(0.0);
                }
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

    private void ComputeElasticCapsule(out double x, out double w, out float stretchX, out float squashY, out float pressDepth)
    {
        double left = _leftEdge.Value;
        double right = _rightEdge.Value;
        if (right < left + 40.0)
        {
            double mid = (left + right) * 0.5;
            left = mid - 20.0;
            right = mid + 20.0;
        }

        double rawW = right - left;
        double baseW = Math.Max(44.0, _targetWidth);
        // Clamp elastic horizontal stretch strictly within 8-14% Apple physical envelope
        double maxStretchW = baseW * 1.135;
        if (rawW > maxStretchW)
        {
            double mid = (left + right) * 0.5;
            rawW = maxStretchW;
            left = mid - rawW * 0.5;
        }

        double stretchRatio = Math.Clamp((rawW - baseW) / baseW, 0.0, 0.14);
        double avgVel = (Math.Abs(_leftEdge.Velocity) + Math.Abs(_rightEdge.Velocity)) * 0.5;
        double velStretch = Math.Clamp(avgVel * 0.000045, 0.0, 0.06);
        double totalStretch = Math.Clamp(Math.Max(stretchRatio, velStretch), 0.0, 0.14);

        x = left;
        w = rawW;
        stretchX = (float)(1.0 + totalStretch);
        // Volume-preserving vertical compression: 2-4% max during peak transit
        squashY = (float)(1.0 - Math.Min(totalStretch * 0.28, 0.04));
        pressDepth = (float)Math.Clamp(_pressDepthSpring.Value, 0.0, 1.0);
    }

    private void UpdateCapsuleVisuals()
    {
        ComputeElasticCapsule(out double x, out double w, out float stretchX, out float squashY, out float pressDepth);

        if (!_hardwareGlassActive)
        {
            CapsuleTranslate.X = x;
            ActiveCapsule.Width = Math.Max(44, w);
            if (!SpringScheduler.ShouldReduceMotion)
            {
                double pressScale = 1.0 - pressDepth * 0.032;
                CapsuleScale.ScaleX = pressScale;
                CapsuleScale.ScaleY = squashY * pressScale;
            }
            else
            {
                CapsuleScale.ScaleX = 1.0;
                CapsuleScale.ScaleY = 1.0;
            }
        }
        else
        {
            ActiveCapsule.Opacity = 0.0;
        }

        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void PositionCapsuleForActive(bool animate, bool isRollback = false)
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
        if (targetHit.ActualWidth < 10)
        {
            Dispatcher.BeginInvoke(() => PositionCapsuleForActive(animate: false), System.Windows.Threading.DispatcherPriority.Render);
            return;
        }

        Point rel = targetHit.TransformToAncestor(TrackInner).Transform(new Point(0, 0));
        double targetLeft = rel.X;
        double targetW = targetHit.ActualWidth;
        double targetRight = targetLeft + targetW;
        _targetWidth = targetW;

        // First appearance: snap position immediately to avoid sliding in from X=0
        if (_capsuleOpacity.Value < 0.05 || !animate || SpringScheduler.ShouldReduceMotion)
        {
            _leftEdge.SnapTo(targetLeft);
            _rightEdge.SnapTo(targetRight);
            if (!SpringScheduler.ShouldReduceMotion && animate)
                _capsuleOpacity.SetTarget(1.0);
            else
                _capsuleOpacity.SnapTo(1.0);
            UpdateCapsuleVisuals();
            return;
        }

        // Independent leading-edge & trailing-edge spring calibration:
        // Leading edge accelerates first (response 0.28s, damping 0.85),
        // trailing edge follows smoothly behind (response 0.37s, damping 0.91) -> organic elastic lens!
        bool movingRight = targetLeft > _leftEdge.Value;
        double leadResponse = isRollback ? 0.31 : 0.28;
        double trailResponse = isRollback ? 0.37 : 0.37;
        double leadDamp = isRollback ? 0.90 : 0.84;
        double trailDamp = isRollback ? 0.94 : 0.91;

        if (movingRight)
        {
            _rightEdge.Configure(leadDamp, leadResponse);
            _leftEdge.Configure(trailDamp, trailResponse);
        }
        else
        {
            _leftEdge.Configure(leadDamp, leadResponse);
            _rightEdge.Configure(trailDamp, trailResponse);
        }

        // Interruptible live-velocity handoff: never resets or queues on rapid 10x switching!
        _leftEdge.SetTarget(targetLeft);
        _rightEdge.SetTarget(targetRight);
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

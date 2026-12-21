using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Aeris.App.Controls;

namespace Aeris.App.Motion;

/// <summary>
/// Attached 60–240 Hz Apple-style spring momentum & subtle rubber-band overscroll behavior
/// for WPF ScrollViewers. Driven by our native VSync SpringValue engine with zero per-frame allocations
/// and instant opt-out via GlobalEnabled (Settings -> Smooth Scrolling) or Reduce Motion.
/// </summary>
public static class SmoothSpringScrollBehavior
{
    public static bool GlobalEnabled { get; set; } = true;

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(SmoothSpringScrollBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached(
            "State",
            typeof(ScrollSpringState),
            typeof(SmoothSpringScrollBehavior),
            new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer sv) return;

        if ((bool)e.NewValue)
        {
            if (sv.GetValue(StateProperty) is null)
            {
                var state = new ScrollSpringState(sv);
                sv.SetValue(StateProperty, state);
            }
        }
        else if (sv.GetValue(StateProperty) is ScrollSpringState oldState)
        {
            oldState.Detach();
            sv.ClearValue(StateProperty);
        }
    }

    private sealed class ScrollSpringState
    {
        private readonly ScrollViewer _sv;
        private readonly SpringValue _offsetSpring;
        private readonly SpringValue _overscrollSpring;
        private TranslateTransform? _overscrollTransform;
        private double _targetOffset;
        private bool _isUpdatingScroll;
        private bool _detached;

        public ScrollSpringState(ScrollViewer sv)
        {
            _sv = sv;
            _targetOffset = sv.VerticalOffset;

            // High-FPS critically-smooth spring (damping 0.94, response 0.22s): buttery momentum, zero jitter
            _offsetSpring = new SpringValue(_targetOffset, dampingRatio: 0.94, response: 0.22)
            {
                Updated = (val, _) => ApplyScrollOffset(val),
                Settled = () => ApplyScrollOffset(_offsetSpring.Value)
            };

            // Subtle iOS / macOS rubber-band bounce when wheeling past top or bottom edge
            _overscrollSpring = new SpringValue(0.0, dampingRatio: 0.76, response: 0.28)
            {
                Updated = (val, _) => ApplyOverscroll(val),
                Settled = () => ApplyOverscroll(0.0)
            };

            _sv.PreviewMouseWheel += OnPreviewMouseWheel;
            _sv.ScrollChanged += OnScrollChanged;
            _sv.Unloaded += OnUnloaded;
        }

        public void Detach()
        {
            if (_detached) return;
            _detached = true;
            _sv.PreviewMouseWheel -= OnPreviewMouseWheel;
            _sv.ScrollChanged -= OnScrollChanged;
            _sv.Unloaded -= OnUnloaded;
            _offsetSpring.SnapTo(_sv.VerticalOffset);
            _overscrollSpring.SnapTo(0.0);
            ApplyOverscroll(0.0);
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _offsetSpring.SnapTo(_sv.VerticalOffset);
            _overscrollSpring.SnapTo(0.0);
            ApplyOverscroll(0.0);
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_isUpdatingScroll) return;

            // User dragged the scrollbar thumb or layout changed — keep spring synchronized cleanly
            double current = _sv.VerticalOffset;
            double max = _sv.ScrollableHeight;
            if (Math.Abs(current - _offsetSpring.Value) > 0.75)
            {
                _targetOffset = Math.Clamp(current, 0.0, max);
                _offsetSpring.SnapTo(_targetOffset);
            }
            else if (_targetOffset > max)
            {
                _targetOffset = max;
                _offsetSpring.SetTarget(max);
            }
        }

        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!GlobalEnabled || SpringScheduler.ShouldReduceMotion)
                return;

            // Let interactive controls with their own wheel handlers (e.g. Equalizer graph, open ComboBox) keep focus
            if (IsInsideWheelConsumer(e.OriginalSource as DependencyObject))
                return;

            double max = _sv.ScrollableHeight;
            if (max <= 0.5)
                return;

            e.Handled = true;

            if (_offsetSpring.IsSettled)
            {
                _targetOffset = _sv.VerticalOffset;
                _offsetSpring.SnapTo(_targetOffset);
            }

            // Responsive macOS-style scroll distance (~84 DIP per standard 120-delta notch)
            double deltaDip = -(e.Delta / 120.0) * 84.0;
            double desired = _targetOffset + deltaDip;

            if (desired < 0.0)
            {
                _targetOffset = 0.0;
                double kick = Math.Clamp(-desired * 0.16, 4.0, 18.0);
                TriggerRubberBand(kick);
            }
            else if (desired > max)
            {
                _targetOffset = max;
                double kick = -Math.Clamp((desired - max) * 0.16, 4.0, 18.0);
                TriggerRubberBand(kick);
            }
            else
            {
                _targetOffset = desired;
            }

            _offsetSpring.SetTarget(_targetOffset);
        }

        private void TriggerRubberBand(double kickDip)
        {
            EnsureOverscrollTransform();
            double next = Math.Clamp(_overscrollSpring.Value + kickDip, -20.0, 20.0);
            _overscrollSpring.SnapTo(next);
            _overscrollSpring.SetTarget(0.0);
        }

        private void EnsureOverscrollTransform()
        {
            if (_overscrollTransform is not null) return;
            if (_sv.Content is not FrameworkElement fe) return;

            if (fe.RenderTransform is TranslateTransform tt && !tt.IsFrozen)
            {
                _overscrollTransform = tt;
            }
            else if (fe.RenderTransform is TransformGroup tg && !tg.IsFrozen)
            {
                _overscrollTransform = new TranslateTransform();
                tg.Children.Add(_overscrollTransform);
            }
            else
            {
                _overscrollTransform = new TranslateTransform();
                fe.RenderTransform = _overscrollTransform;
            }
        }

        private void ApplyScrollOffset(double value)
        {
            double max = _sv.ScrollableHeight;
            double clamped = Math.Clamp(value, 0.0, Math.Max(0.0, max));
            _isUpdatingScroll = true;
            try
            {
                _sv.ScrollToVerticalOffset(clamped);
            }
            finally
            {
                _isUpdatingScroll = false;
            }
        }

        private void ApplyOverscroll(double y)
        {
            if (_overscrollTransform is not null)
                _overscrollTransform.Y = Math.Abs(y) < 0.05 ? 0.0 : y;
        }

        private static bool IsInsideWheelConsumer(DependencyObject? src)
        {
            var cur = src;
            while (cur is not null)
            {
                if (cur is EqualizerGraphControl) return true;
                if (cur is ComboBox cb && cb.IsDropDownOpen) return true;
                cur = VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
            }
            return false;
        }
    }
}

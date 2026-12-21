using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Aeris.App.Controls;

namespace Aeris.App.Motion;

/// <summary>
/// Attached 60–240 Hz smooth critically-damped spring scroll behavior for WPF ScrollViewers.
/// Driven by our native VSync SpringValue engine with zero edge jitter, zero per-frame allocations,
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
        private double _targetOffset;
        private bool _isUpdatingScroll;
        private bool _detached;

        public ScrollSpringState(ScrollViewer sv)
        {
            _sv = sv;
            _targetOffset = sv.VerticalOffset;

            // Critically-smooth high-FPS spring (damping 0.96, response 0.21s): buttery glide, zero overshoot/jitter
            _offsetSpring = new SpringValue(_targetOffset, dampingRatio: 0.96, response: 0.21);
            _offsetSpring.Updated = (val, _) => ApplyScrollOffset(val);
            _offsetSpring.Settled = () => ApplyScrollOffset(_targetOffset);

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
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _targetOffset = _sv.VerticalOffset;
            _offsetSpring.SnapTo(_targetOffset);
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_isUpdatingScroll) return;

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

            double deltaDip = -(e.Delta / 120.0) * 84.0;
            double next = Math.Clamp(_targetOffset + deltaDip, 0.0, max);

            // Already cleanly at top or bottom edge — stay rock-solid with zero twitch
            if (Math.Abs(next - _targetOffset) < 0.01 && Math.Abs(_sv.VerticalOffset - next) < 0.5)
                return;

            _targetOffset = next;
            _offsetSpring.SetTarget(_targetOffset);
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

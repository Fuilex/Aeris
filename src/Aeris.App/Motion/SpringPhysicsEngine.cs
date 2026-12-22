using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace Aeris.App.Motion;

/// <summary>
/// Apple-style real-time damped harmonic oscillator spring solver.
/// Parameterized by (dampingRatio, responseSeconds) from WWDC "Designing Fluid Interfaces".
/// Naturally interruptible: retargeting preserves live position AND live velocity!
/// Runs locked to CompositionTarget.Rendering (60 / 120 / 144 / 165 / 240 Hz).
/// </summary>
public sealed class SpringValue
{
    private double _value;
    private double _velocity;
    private double _target;
    private double _dampingRatio;
    private double _response;
    private bool _isSettled = true;

    public double Value => _value;
    public double Velocity => _velocity;
    public double Target => _target;
    public bool IsSettled => _isSettled;

    public Action<double, double>? Updated { get; set; } // (value, velocity)
    public Action? Settled { get; set; }

    public SpringValue(double initialValue = 0, double dampingRatio = 1.0, double response = 0.34)
    {
        _value = initialValue;
        _target = initialValue;
        _dampingRatio = Math.Clamp(dampingRatio, 0.25, 2.0);
        _response = Math.Max(0.05, response);
    }

    public void Configure(double dampingRatio, double response)
    {
        _dampingRatio = Math.Clamp(dampingRatio, 0.25, 2.0);
        _response = Math.Max(0.05, response);
    }

    public void SnapTo(double value)
    {
        _value = value;
        _target = value;
        _velocity = 0;
        _isSettled = true;
        Updated?.Invoke(_value, 0);
    }

    public void SetTarget(double target, double? initialVelocity = null)
    {
        _target = target;
        if (initialVelocity.HasValue)
            _velocity = initialVelocity.Value;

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
        SpringScheduler.Register(this);
    }

    internal bool Step(double dt)
    {
        if (_isSettled) return false;

        // Sub-step for unconditional numerical stability even at 60Hz with snappy springs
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

        double epsPos = Math.Max(0.0008, Math.Abs(_target) * 0.0004);
        if (Math.Abs(_value - _target) <= epsPos && Math.Abs(_velocity) <= 0.025)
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

/// <summary>
/// Single shared display-refresh tick driver hooked to CompositionTarget.Rendering.
/// Zero idle CPU: automatically unhooks itself the instant all springs settle!
/// </summary>
public static class SpringScheduler
{
    private static readonly List<SpringValue> Active = new();
    private static readonly object Gate = new();
    private static bool _hooked;
    private static TimeSpan _lastRenderTime = TimeSpan.MinValue;
    private static long _lastTicks;

    public static bool ReduceMotionOverride { get; set; }
    internal static bool ForceMotionForDocs { get; set; }

    public static bool ShouldReduceMotion =>
        !ForceMotionForDocs && (ReduceMotionOverride || !SystemParameters.ClientAreaAnimation);

    public static void Register(SpringValue spring)
    {
        lock (Gate)
        {
            if (!Active.Contains(spring))
                Active.Add(spring);

            if (!_hooked)
            {
                _hooked = true;
                _lastRenderTime = TimeSpan.MinValue;
                _lastTicks = Stopwatch.GetTimestamp();
                CompositionTarget.Rendering += OnRendering;
            }
        }
    }

    private static void OnRendering(object? sender, EventArgs e)
    {
        double dt;
        if (e is RenderingEventArgs rea)
        {
            // Deduplicate duplicate WPF CompositionTarget.Rendering callbacks fired for the same DWM vsync frame
            if (rea.RenderingTime == _lastRenderTime)
                return;

            if (_lastRenderTime == TimeSpan.MinValue)
            {
                _lastRenderTime = rea.RenderingTime;
                _lastTicks = Stopwatch.GetTimestamp();
                return;
            }

            dt = (rea.RenderingTime - _lastRenderTime).TotalSeconds;
            _lastRenderTime = rea.RenderingTime;
            _lastTicks = Stopwatch.GetTimestamp();
        }
        else
        {
            long now = Stopwatch.GetTimestamp();
            dt = (now - _lastTicks) / (double)Stopwatch.Frequency;
            _lastTicks = now;
        }

        // Clamp delta time strictly to smooth compositor frame bounds so stalls never cause jumps
        if (dt <= 0.0005) return;
        if (dt > 0.033) dt = 0.016667;

        List<SpringValue> snapshot;
        lock (Gate)
        {
            snapshot = [.. Active];
        }

        foreach (var s in snapshot)
        {
            s.Step(dt);
        }

        lock (Gate)
        {
            Active.RemoveAll(s => s.IsSettled);
            if (Active.Count == 0 && _hooked)
            {
                _hooked = false;
                _lastRenderTime = TimeSpan.MinValue;
                CompositionTarget.Rendering -= OnRendering;
            }
        }
    }

    internal static void StepManualForDocs(double dt)
    {
        List<SpringValue> snapshot;
        lock (Gate)
        {
            snapshot = [.. Active];
        }
        foreach (var s in snapshot)
        {
            s.Step(dt);
        }
        lock (Gate)
        {
            Active.RemoveAll(s => s.IsSettled);
        }
    }
}

/// <summary>
/// Reusable Apple press-scale interaction enhancer (pointer-down 0.965 -> spring release 1.0).
/// Attachable to any FrameworkElement with zero layout invalidation.
/// </summary>
public static class SpringInteraction
{
    public static void AttachPressScale(FrameworkElement element, double pressedScale = 0.962)
    {
        var scale = new ScaleTransform(1.0, 1.0);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = scale;

        var spring = new SpringValue(1.0, dampingRatio: 0.78, response: 0.22)
        {
            Updated = (val, _) =>
            {
                scale.ScaleX = val;
                scale.ScaleY = val;
            }
        };

        element.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (SpringScheduler.ShouldReduceMotion) return;
            spring.Configure(0.92, 0.14);
            spring.SetTarget(pressedScale);
        };

        element.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (SpringScheduler.ShouldReduceMotion) return;
            spring.Configure(0.76, 0.26);
            spring.SetTarget(1.0);
        };

        element.MouseLeave += (_, _) =>
        {
            if (SpringScheduler.ShouldReduceMotion) return;
            spring.Configure(0.84, 0.24);
            spring.SetTarget(1.0);
        };
    }
}

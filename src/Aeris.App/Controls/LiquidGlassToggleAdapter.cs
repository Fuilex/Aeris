using System.Numerics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Aeris.App.Motion;
using Aeris.App.Rendering;

namespace Aeris.App.Controls;

/// <summary>
/// Upgrades a standard WPF ToggleButton to a hardware Liquid Glass toggle switch:
/// renders its colored track (#30D158 Apple Green when ON, translucent neutral when OFF)
/// directly into the GPU SceneRT backing layer and renders a spring-driven refractive glass thumb
/// over it so the thumb physically refracts the underlying track color and elongates slightly on press.
/// Automatically falls back to the native WPF AppleToggleSwitchStyle when GPU glass is inactive.
/// </summary>
public sealed class LiquidGlassToggleAdapter
{
    private readonly ToggleButton _toggle;
    private readonly SpringValue _slideSpring;
    private readonly SpringValue _pressSpring;
    private bool _hardwareGlassActive;

    public event EventHandler? VisualStateChanged;

    public bool IsAnimating => !_slideSpring.IsSettled || !_pressSpring.IsSettled;

    public LiquidGlassToggleAdapter(ToggleButton toggle)
    {
        _toggle = toggle;

        bool initialOn = toggle.IsChecked == true;
        _slideSpring = new SpringValue(initialOn ? 1.0 : 0.0, dampingRatio: 0.84, response: 0.24)
        {
            Updated = (_, _) => VisualStateChanged?.Invoke(this, EventArgs.Empty),
            Settled = () => VisualStateChanged?.Invoke(this, EventArgs.Empty)
        };

        _pressSpring = new SpringValue(0.0, dampingRatio: 0.88, response: 0.16)
        {
            Updated = (_, _) => VisualStateChanged?.Invoke(this, EventArgs.Empty),
            Settled = () => VisualStateChanged?.Invoke(this, EventArgs.Empty)
        };

        _toggle.Checked += (_, _) => OnCheckedChanged(true);
        _toggle.Unchecked += (_, _) => OnCheckedChanged(false);
        _toggle.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (!_toggle.IsEnabled) return;
            if (!SpringScheduler.ShouldReduceMotion)
                _pressSpring.SetTarget(1.0);
        };
        _toggle.PreviewMouseLeftButtonUp += (_, _) => _pressSpring.SetTarget(0.0);
        _toggle.MouseLeave += (_, _) => _pressSpring.SetTarget(0.0);
    }

    public void SetHardwareGlassActive(bool active)
    {
        if (_hardwareGlassActive == active) return;
        _hardwareGlassActive = active;
        // Keep full hit-testing, accessibility, and keyboard focus while GPU renders the optical toggle
        _toggle.Opacity = active ? 0.002 : 1.0;
    }

    public void SnapToCurrentState()
    {
        _slideSpring.SnapTo(_toggle.IsChecked == true ? 1.0 : 0.0);
        _pressSpring.SnapTo(0.0);
    }

    private void OnCheckedChanged(bool isOn)
    {
        if (SpringScheduler.ShouldReduceMotion || !_toggle.IsVisible)
            _slideSpring.SnapTo(isOn ? 1.0 : 0.0);
        else
            _slideSpring.SetTarget(isOn ? 1.0 : 0.0);
        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool TryBuildGpuPrimitives(
        Visual viewportRoot,
        bool isDark,
        float hostOpacity,
        float slideOffsetX,
        out SceneBackingPatch trackPatch,
        out GlassElementDescriptor trackGlass,
        out GlassElementDescriptor thumbGlass)
    {
        trackPatch = new SceneBackingPatch { CornerRadius = -1f };
        trackGlass = default;
        thumbGlass = default;

        if (!_hardwareGlassActive || !_toggle.IsVisible || hostOpacity <= 0.01f || _toggle.ActualWidth < 20)
            return false;

        try
        {
            Point origin = _toggle.TransformToAncestor(viewportRoot).Transform(new Point(0, 0));
            float tx = (float)origin.X + slideOffsetX;
            float ty = (float)origin.Y;
            float tw = (float)_toggle.ActualWidth;
            float th = (float)_toggle.ActualHeight;

            float slide = (float)Math.Clamp(_slideSpring.Value, 0.0, 1.0);
            float press = (float)Math.Clamp(_pressSpring.Value, 0.0, 1.0);
            float enabledAlpha = _toggle.IsEnabled ? 1.0f : 0.42f;
            float effOpacity = hostOpacity * enabledAlpha;

            // Colored backing track rendered into SceneRT so the glass thumb refracts vivid green/neutral!
            Vector3 offCol = isDark ? new Vector3(0.24f, 0.25f, 0.29f) : new Vector3(0.76f, 0.78f, 0.82f);
            Vector3 onCol = isDark ? new Vector3(0.19f, 0.82f, 0.35f) : new Vector3(0.20f, 0.78f, 0.35f);
            Vector3 trackCol = Vector3.Lerp(offCol, onCol, slide);

            trackPatch = new SceneBackingPatch
            {
                X = tx,
                Y = ty,
                Width = tw,
                Height = th,
                CornerRadius = th * 0.5f,
                ColorRgb = trackCol
            };

            // Visible glossy toggle housing rendered above QuietCard, below ToggleThumb
            trackGlass = new GlassElementDescriptor
            {
                X = tx,
                Y = ty,
                Width = tw,
                Height = th,
                CornerRadius = th * 0.5f,
                Opacity = effOpacity,
                TintRgb = trackCol,
                Material = new GlassMaterialParameters(
                    Ior: 1.35f,
                    EdgeWidthDip: 4.5f,
                    MaxRefractionOffsetDip: 1.8f,
                    CentralCurvatureDip: 0.15f,
                    Roughness: 0.10f,
                    RimWidthDip: 0.75f,
                    DispersionPx: 0.0f,
                    ReflectionStrength: 0.35f,
                    TintOpacity: 0.86f,
                    GrainStrength: 0.003f)
            };

            // Movable glass thumb with subtle horizontal elongation on press (iOS 26 Liquid Glass toggle feel)
            float baseThumb = th - 5.0f; // 21 DIP on 26 DIP track
            float stretchW = baseThumb * (1.0f + press * 0.16f);
            float squashH = baseThumb * (1.0f - press * 0.04f);
            float travel = MathF.Max(0f, tw - 5.0f - stretchW);
            float thumbX = tx + 2.5f + travel * slide;
            float thumbY = ty + (th - squashH) * 0.5f;

            // Authentic iOS 26 UISwitch behavior: crisp glossy white pill at rest,
            // morphs into crystal-clear Liquid Glass refracting the green track while pressed/sliding!
            float transitActivity = MathF.Max(press, MathF.Min(1.0f, MathF.Abs((float)_slideSpring.Velocity) * 0.18f));
            var mat = GlassMaterialParameters.ToggleThumb with
            {
                TintOpacity = 0.96f - transitActivity * 0.56f,
                MaxRefractionOffsetDip = 1.6f + transitActivity * 2.8f,
                ReflectionStrength = 0.38f + transitActivity * 0.52f
            };

            thumbGlass = new GlassElementDescriptor
            {
                X = thumbX,
                Y = thumbY,
                Width = stretchW,
                Height = squashH,
                CornerRadius = squashH * 0.5f,
                StretchX = 1.0f + press * 0.10f,
                SquashY = 1.0f - press * 0.03f,
                Opacity = effOpacity,
                PressDepth = press,
                TintRgb = new Vector3(0.97f, 0.98f, 1.00f),
                Material = mat
            };
            return true;
        }
        catch
        {
            return false;
        }
    }
}

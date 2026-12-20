using System.Numerics;
using System.Windows;

namespace Aeris.App.Rendering;

/// <summary>
/// Controls dynamic virtual lighting across all Liquid Glass surfaces:
/// - Tracks pointer position with organic 140 ms exponential inertia (zero white spotlight blob).
/// - Smoothly returns to default studio lighting when cursor leaves the window.
/// - Interpolates mode-reactive ambient tint in linear RGB color space.
/// </summary>
public sealed class GlassLightingController
{
    private Vector2 _targetCursorDip = new(-1000f, -1000f);
    private Vector2 _smoothedCursorDip = new(160f, 80f);
    private float _targetPresence;
    private float _smoothedPresence;

    private Vector3 _currentAmbientLinear = new(0.85f, 0.90f, 1.0f);
    private Vector3 _targetAmbientLinear = new(0.85f, 0.90f, 1.0f);

    public bool IsAnimating =>
        MathF.Abs(_smoothedPresence - _targetPresence) > 0.004f
        || (_smoothedPresence > 0.004f && Vector2.DistanceSquared(_smoothedCursorDip, _targetCursorDip) > 0.25f)
        || Vector3.DistanceSquared(_currentAmbientLinear, _targetAmbientLinear) > 0.0001f;

    public void OnPointerMove(Point posDip)
    {
        var next = new Vector2((float)posDip.X, (float)posDip.Y);
        if (_smoothedPresence < 0.01f)
            _smoothedCursorDip = next;
        _targetCursorDip = next;
        _targetPresence = 1.0f;
    }

    public void OnPointerLeave()
    {
        _targetPresence = 0.0f;
    }

    public void SetTargetAmbientLinear(Vector3 linearRgb)
    {
        _targetAmbientLinear = linearRgb;
    }

    public void SnapAmbientLinear(Vector3 linearRgb)
    {
        _targetAmbientLinear = linearRgb;
        _currentAmbientLinear = linearRgb;
    }

    public void Step(double dt)
    {
        float fdt = (float)Math.Clamp(dt, 0.001, 0.05);

        // ~140 ms inertia (within requested 100-180 ms feel)
        float cursorAlpha = 1.0f - MathF.Exp(-fdt / 0.135f);
        float presenceAlpha = 1.0f - MathF.Exp(-fdt / (_targetPresence > _smoothedPresence ? 0.120f : 0.175f));
        float ambientAlpha = 1.0f - MathF.Exp(-fdt / 0.320f);

        _smoothedCursorDip = Vector2.Lerp(_smoothedCursorDip, _targetCursorDip, cursorAlpha);
        _smoothedPresence += (_targetPresence - _smoothedPresence) * presenceAlpha;
        if (_smoothedPresence < 0.002f && _targetPresence == 0f) _smoothedPresence = 0f;

        _currentAmbientLinear = Vector3.Lerp(_currentAmbientLinear, _targetAmbientLinear, ambientAlpha);
    }

    /// <summary>
    /// Computes normalized cursor coordinates relative to a specific glass element
    /// and smooth distance-attenuated proximity weight [0..1].
    /// </summary>
    public (Vector2 LocalNorm, float Proximity) EvaluateForElement(in GlassElementDescriptor el)
    {
        if (_smoothedPresence <= 0.002f || el.Width < 2f || el.Height < 2f)
            return (Vector2.Zero, 0f);

        float cx = el.X + el.Width * 0.5f;
        float cy = el.Y + el.Height * 0.5f;
        float hx = el.Width * 0.5f;
        float hy = el.Height * 0.5f;

        float dx = _smoothedCursorDip.X - cx;
        float dy = _smoothedCursorDip.Y - cy;

        Vector2 localNorm = new(
            Math.Clamp(dx / MathF.Max(16f, hx), -2.0f, 2.0f),
            Math.Clamp(dy / MathF.Max(16f, hy), -2.0f, 2.0f));

        // Distance from element's outer box in DIP (0 when cursor is directly over element)
        float outX = MathF.Max(0f, MathF.Abs(dx) - hx);
        float outY = MathF.Max(0f, MathF.Abs(dy) - hy);
        float outsideDist = MathF.Sqrt(outX * outX + outY * outY);

        // Smooth falloff over 110 DIP around element so approaching cursor gently wakes rim reflections
        float spatialWeight = MathF.Exp(-(outsideDist * outsideDist) / (110f * 110f));
        return (localNorm, Math.Clamp(spatialWeight * _smoothedPresence, 0f, 1f));
    }

    public Vector3 GetAmbientSrgb() => new(
        GlassColorMath.LinearToSrgb(_currentAmbientLinear.X),
        GlassColorMath.LinearToSrgb(_currentAmbientLinear.Y),
        GlassColorMath.LinearToSrgb(_currentAmbientLinear.Z));
}

using System.Windows.Media;

namespace Aeris.App.Rendering;

public enum GlassQualityLevel
{
    High,
    Balanced,
    Fallback
}

public enum GlassDebugViewMode
{
    Glass = 0,
    Normals = 1,
    Displacement = 2
}

/// <summary>
/// Physically motivated optical parameters for a Liquid Glass surface.
/// Tuned per element class so large capsules feel like sculpted lenses while small toggles
/// and quiet settings cards stay crisp, subtle, and never look like muddy water.
/// </summary>
public readonly record struct GlassMaterialParameters(
    float Ior,
    float EdgeWidthDip,
    float MaxRefractionOffsetDip,
    float CentralCurvatureDip,
    float Roughness,
    float RimWidthDip,
    float DispersionPx,
    float ReflectionStrength,
    float TintOpacity,
    float GrainStrength)
{
    /// <summary>Elastic active pill inside ListeningModeBar — refined iOS 26 / 27 tinted Liquid Glass.</summary>
    public static GlassMaterialParameters ModeCapsule => new(
        Ior: 1.42f,
        EdgeWidthDip: 6.0f,
        MaxRefractionOffsetDip: 3.4f,
        CentralCurvatureDip: 0.35f,
        Roughness: 0.14f,
        RimWidthDip: 0.90f,
        DispersionPx: 0.18f,
        ReflectionStrength: 0.85f,
        TintOpacity: 0.78f,
        GrainStrength: 0.004f);

    /// <summary>Shared outer glass track of ListeningModeBar — sleek iOS 26 translucent platter.</summary>
    public static GlassMaterialParameters ModeTrack => new(
        Ior: 1.38f,
        EdgeWidthDip: 5.5f,
        MaxRefractionOffsetDip: 2.6f,
        CentralCurvatureDip: 0.18f,
        Roughness: 0.24f,
        RimWidthDip: 0.85f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.68f,
        TintOpacity: 0.38f,
        GrainStrength: 0.004f);

    /// <summary>Small circular glass buttons for Settings / Close — SwiftUI .buttonStyle(.glass).</summary>
    public static GlassMaterialParameters CircularButton => new(
        Ior: 1.40f,
        EdgeWidthDip: 4.5f,
        MaxRefractionOffsetDip: 2.4f,
        CentralCurvatureDip: 0.25f,
        Roughness: 0.18f,
        RimWidthDip: 0.80f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.72f,
        TintOpacity: 0.18f,
        GrainStrength: 0.003f);

    /// <summary>Volume slider glass housing track — crisp Control Center translucent trough.</summary>
    public static GlassMaterialParameters VolumeTrack => new(
        Ior: 1.37f,
        EdgeWidthDip: 5.0f,
        MaxRefractionOffsetDip: 2.2f,
        CentralCurvatureDip: 0.12f,
        Roughness: 0.24f,
        RimWidthDip: 0.80f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.56f,
        TintOpacity: 0.26f,
        GrainStrength: 0.003f);

    /// <summary>Volume slider smooth sculpted white iOS 26 fill (subtly clarifies while dragging).</summary>
    public static GlassMaterialParameters VolumeFill => new(
        Ior: 1.38f,
        EdgeWidthDip: 4.5f,
        MaxRefractionOffsetDip: 1.8f,
        CentralCurvatureDip: 0.12f,
        Roughness: 0.08f,
        RimWidthDip: 0.75f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.35f,
        TintOpacity: 0.94f,
        GrainStrength: 0.002f);

    /// <summary>iOS 26 UISwitch thumb: clean glossy white at rest, turns crystal Liquid Glass while pressed.</summary>
    public static GlassMaterialParameters ToggleThumb => new(
        Ior: 1.40f,
        EdgeWidthDip: 4.5f,
        MaxRefractionOffsetDip: 2.2f,
        CentralCurvatureDip: 0.22f,
        Roughness: 0.06f,
        RimWidthDip: 0.70f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.42f,
        TintOpacity: 0.96f,
        GrainStrength: 0.002f);

    /// <summary>Quiet calm translucent card for grouped controls (iOS 26 surface — never glossy lens).</summary>
    public static GlassMaterialParameters QuietCard => new(
        Ior: 1.35f,
        EdgeWidthDip: 4.0f,
        MaxRefractionOffsetDip: 1.2f,
        CentralCurvatureDip: 0.05f,
        Roughness: 0.28f,
        RimWidthDip: 0.75f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.32f,
        TintOpacity: 0.22f,
        GrainStrength: 0.003f);

    /// <summary>High-clarity test capsule for --glass-debug optical verification.</summary>
    public static GlassMaterialParameters DebugCapsule => new(
        Ior: 1.46f,
        EdgeWidthDip: 13.0f,
        MaxRefractionOffsetDip: 9.0f,
        CentralCurvatureDip: 1.10f,
        Roughness: 0.14f,
        RimWidthDip: 1.15f,
        DispersionPx: 0.45f,
        ReflectionStrength: 1.0f,
        TintOpacity: 0.14f,
        GrainStrength: 0.006f);
}

public static class GlassColorMath
{
    public static (float R, float G, float B) ToLinear(Color c) => (
        SrgbToLinear(c.R / 255f),
        SrgbToLinear(c.G / 255f),
        SrgbToLinear(c.B / 255f));

    public static (float R, float G, float B) ToNorm(Color c) => (
        c.R / 255f,
        c.G / 255f,
        c.B / 255f);

    public static (float R, float G, float B) LerpLinearToSrgb(
        (float R, float G, float B) aLin,
        (float R, float G, float B) bLin,
        float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        float r = aLin.R + (bLin.R - aLin.R) * t;
        float g = aLin.G + (bLin.G - aLin.G) * t;
        float b = aLin.B + (bLin.B - aLin.B) * t;
        return (LinearToSrgb(r), LinearToSrgb(g), LinearToSrgb(b));
    }

    public static float SrgbToLinear(float v) =>
        v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);

    public static float LinearToSrgb(float v)
    {
        v = Math.Clamp(v, 0f, 1f);
        return v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1f / 2.4f) - 0.055f;
    }
}

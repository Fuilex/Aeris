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
    /// <summary>Flat iOS 26 / 27 tinted active capsule (flat vivid accent + crisp diagonal rim).</summary>
    public static GlassMaterialParameters ModeCapsule => new(
        Ior: 1.40f,
        EdgeWidthDip: 4.5f,
        MaxRefractionOffsetDip: 2.6f,
        CentralCurvatureDip: 0.0f,
        Roughness: 0.18f,
        RimWidthDip: 1.20f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.90f,
        TintOpacity: 0.86f,
        GrainStrength: 0.003f);

    /// <summary>Flat iOS 26 / 27 translucent platter for ListeningModeBar.</summary>
    public static GlassMaterialParameters ModeTrack => new(
        Ior: 1.38f,
        EdgeWidthDip: 4.5f,
        MaxRefractionOffsetDip: 2.4f,
        CentralCurvatureDip: 0.0f,
        Roughness: 0.30f,
        RimWidthDip: 1.15f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.78f,
        TintOpacity: 0.24f,
        GrainStrength: 0.003f);

    /// <summary>Flat iOS 26 / 27 circular glass buttons (Settings / Close) matching reference circles.</summary>
    public static GlassMaterialParameters CircularButton => new(
        Ior: 1.40f,
        EdgeWidthDip: 4.0f,
        MaxRefractionOffsetDip: 2.4f,
        CentralCurvatureDip: 0.0f,
        Roughness: 0.26f,
        RimWidthDip: 1.15f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.85f,
        TintOpacity: 0.16f,
        GrainStrength: 0.003f);

    /// <summary>Flat iOS 26 / 27 translucent housing for Volume Slider.</summary>
    public static GlassMaterialParameters VolumeTrack => new(
        Ior: 1.37f,
        EdgeWidthDip: 4.0f,
        MaxRefractionOffsetDip: 2.0f,
        CentralCurvatureDip: 0.0f,
        Roughness: 0.28f,
        RimWidthDip: 1.10f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.72f,
        TintOpacity: 0.20f,
        GrainStrength: 0.003f);

    /// <summary>Clean flat iOS 26 white volume fill (clarifies smoothly while dragging).</summary>
    public static GlassMaterialParameters VolumeFill => new(
        Ior: 1.38f,
        EdgeWidthDip: 3.5f,
        MaxRefractionOffsetDip: 1.5f,
        CentralCurvatureDip: 0.0f,
        Roughness: 0.10f,
        RimWidthDip: 0.90f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.35f,
        TintOpacity: 0.94f,
        GrainStrength: 0.002f);

    /// <summary>Flat iOS 26 UISwitch thumb: pure clean white at rest, crystal glass while pressed/sliding.</summary>
    public static GlassMaterialParameters ToggleThumb => new(
        Ior: 1.40f,
        EdgeWidthDip: 3.8f,
        MaxRefractionOffsetDip: 2.0f,
        CentralCurvatureDip: 0.0f,
        Roughness: 0.08f,
        RimWidthDip: 0.95f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.45f,
        TintOpacity: 0.96f,
        GrainStrength: 0.002f);

    /// <summary>Quiet flat translucent card for grouped controls (preserves calm hierarchy).</summary>
    public static GlassMaterialParameters QuietCard => new(
        Ior: 1.35f,
        EdgeWidthDip: 3.5f,
        MaxRefractionOffsetDip: 1.0f,
        CentralCurvatureDip: 0.0f,
        Roughness: 0.32f,
        RimWidthDip: 1.05f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.48f,
        TintOpacity: 0.20f,
        GrainStrength: 0.003f);

    /// <summary>High-clarity test capsule for --glass-debug optical verification.</summary>
    public static GlassMaterialParameters DebugCapsule => new(
        Ior: 1.46f,
        EdgeWidthDip: 13.0f,
        MaxRefractionOffsetDip: 9.0f,
        CentralCurvatureDip: 1.10f,
        Roughness: 0.14f,
        RimWidthDip: 1.25f,
        DispersionPx: 0.45f,
        ReflectionStrength: 1.0f,
        TintOpacity: 0.12f,
        GrainStrength: 0.005f);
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

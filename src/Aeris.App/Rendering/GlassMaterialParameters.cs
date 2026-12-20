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
    /// <summary>Elastic active pill inside ListeningModeBar — flagship Liquid Glass lens.</summary>
    public static GlassMaterialParameters ModeCapsule => new(
        Ior: 1.46f,
        EdgeWidthDip: 11.5f,
        MaxRefractionOffsetDip: 7.5f,
        CentralCurvatureDip: 1.15f,
        Roughness: 0.12f,
        RimWidthDip: 1.15f,
        DispersionPx: 0.42f,
        ReflectionStrength: 1.0f,
        TintOpacity: 0.54f,
        GrainStrength: 0.008f);

    /// <summary>Shared outer glass track of ListeningModeBar.</summary>
    public static GlassMaterialParameters ModeTrack => new(
        Ior: 1.42f,
        EdgeWidthDip: 10.0f,
        MaxRefractionOffsetDip: 5.8f,
        CentralCurvatureDip: 0.65f,
        Roughness: 0.18f,
        RimWidthDip: 0.95f,
        DispersionPx: 0.25f,
        ReflectionStrength: 0.78f,
        TintOpacity: 0.26f,
        GrainStrength: 0.007f);

    /// <summary>Small circular glass lenses for Settings / Close header buttons.</summary>
    public static GlassMaterialParameters CircularButton => new(
        Ior: 1.44f,
        EdgeWidthDip: 7.5f,
        MaxRefractionOffsetDip: 5.0f,
        CentralCurvatureDip: 0.85f,
        Roughness: 0.14f,
        RimWidthDip: 0.95f,
        DispersionPx: 0.30f,
        ReflectionStrength: 0.88f,
        TintOpacity: 0.22f,
        GrainStrength: 0.006f);

    /// <summary>Volume slider glass housing track.</summary>
    public static GlassMaterialParameters VolumeTrack => new(
        Ior: 1.40f,
        EdgeWidthDip: 8.5f,
        MaxRefractionOffsetDip: 4.8f,
        CentralCurvatureDip: 0.45f,
        Roughness: 0.18f,
        RimWidthDip: 0.90f,
        DispersionPx: 0.22f,
        ReflectionStrength: 0.72f,
        TintOpacity: 0.24f,
        GrainStrength: 0.006f);

    /// <summary>Volume slider sculpted active liquid-glass fill.</summary>
    public static GlassMaterialParameters VolumeFill => new(
        Ior: 1.45f,
        EdgeWidthDip: 9.0f,
        MaxRefractionOffsetDip: 4.5f,
        CentralCurvatureDip: 0.60f,
        Roughness: 0.08f,
        RimWidthDip: 1.0f,
        DispersionPx: 0.20f,
        ReflectionStrength: 0.85f,
        TintOpacity: 0.86f,
        GrainStrength: 0.005f);

    /// <summary>Compact glass thumb on toggle switches (subtler optical bend for small size).</summary>
    public static GlassMaterialParameters ToggleThumb => new(
        Ior: 1.39f,
        EdgeWidthDip: 5.5f,
        MaxRefractionOffsetDip: 3.2f,
        CentralCurvatureDip: 0.55f,
        Roughness: 0.08f,
        RimWidthDip: 0.75f,
        DispersionPx: 0.18f,
        ReflectionStrength: 0.78f,
        TintOpacity: 0.74f,
        GrainStrength: 0.004f);

    /// <summary>Quiet matte frosted cards for grouped settings / status (preserves visual hierarchy).</summary>
    public static GlassMaterialParameters QuietCard => new(
        Ior: 1.36f,
        EdgeWidthDip: 7.0f,
        MaxRefractionOffsetDip: 3.4f,
        CentralCurvatureDip: 0.20f,
        Roughness: 0.22f,
        RimWidthDip: 0.80f,
        DispersionPx: 0.0f,
        ReflectionStrength: 0.48f,
        TintOpacity: 0.20f,
        GrainStrength: 0.007f);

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

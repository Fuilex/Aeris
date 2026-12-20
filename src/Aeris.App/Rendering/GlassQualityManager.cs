using System.Windows.Media;

namespace Aeris.App.Rendering;

/// <summary>
/// Manages Liquid Glass quality tiers (High / Balanced / Fallback) without ever
/// silently misrepresenting Fallback as full GPU refraction.
/// </summary>
public sealed class GlassQualityManager
{
    public GlassQualityLevel ActiveQuality { get; private set; } = GlassQualityLevel.High;
    public string BackendDescription { get; private set; } = "Initializing…";

    public bool AllowDispersion => ActiveQuality == GlassQualityLevel.High;
    public bool AllowHalfResBlur => ActiveQuality != GlassQualityLevel.Fallback;
    public float BlurResolutionScale => ActiveQuality == GlassQualityLevel.High ? 0.50f : 0.35f;

    public void ConfigureFromHardware(bool d3d11Ready, bool isHardwareAdapter)
    {
        if (!d3d11Ready)
        {
            ActiveQuality = GlassQualityLevel.Fallback;
            BackendDescription = "Fallback (WPF Composition — D3D11 Shared Surface Unavailable)";
            return;
        }

        int tier = RenderCapability.Tier >> 16;
        if (isHardwareAdapter && tier >= 2)
        {
            ActiveQuality = GlassQualityLevel.High;
            BackendDescription = "Direct3D 11 + D3D9Ex Shared Surface (HLSL SM5.0 • High)";
        }
        else if (isHardwareAdapter)
        {
            ActiveQuality = GlassQualityLevel.Balanced;
            BackendDescription = "Direct3D 11 + D3D9Ex Shared Surface (HLSL SM5.0 • Balanced)";
        }
        else
        {
            ActiveQuality = GlassQualityLevel.Balanced;
            BackendDescription = "Direct3D 11 WARP + D3D9Ex Shared Surface (HLSL SM5.0 • Balanced)";
        }
    }

    public void SetManualQuality(GlassQualityLevel quality)
    {
        if (ActiveQuality == GlassQualityLevel.Fallback && quality != GlassQualityLevel.Fallback)
            return;
        ActiveQuality = quality;
    }
}

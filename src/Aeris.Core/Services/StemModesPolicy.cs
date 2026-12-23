using System.Numerics;
using Aeris.Core.Models;

namespace Aeris.Core.Services;

/// <summary>
/// Validates and sanitizes stem/button press-and-hold cycle bitmasks (AACP 0x09 ID 0x1A)
/// against the active pair's model capabilities and Allow Off state.
/// </summary>
public static class StemModesPolicy
{
    public static StemModes GetSupportedMask(DeviceCapabilities caps, bool allowOff)
    {
        StemModes mask = StemModes.None;
        if (caps.SupportsOffMode && (!caps.RequiresAllowOffSetting || allowOff))
            mask |= StemModes.Off;
        if (caps.SupportsNoiseCancellation)
            mask |= StemModes.NoiseCancellation;
        if (caps.SupportsTransparency)
            mask |= StemModes.Transparency;
        if (caps.SupportsAdaptive)
            mask |= StemModes.Adaptive;
        return mask;
    }

    public static bool TryValidate(
        StemModes requested,
        DeviceCapabilities caps,
        bool allowOff,
        out StemModes sanitized,
        out string? errorReason)
    {
        StemModes supported = GetSupportedMask(caps, allowOff);
        sanitized = requested & supported;

        if (BitOperations.PopCount((uint)supported) < 2)
        {
            errorReason = "model-lacks-two-modes";
            return false;
        }

        if (BitOperations.PopCount((uint)sanitized) < 2)
        {
            errorReason = "minimum-two-modes-required";
            return false;
        }

        errorReason = null;
        return true;
    }

    /// <summary>
    /// Computes the safe fallback stem cycle when Allow Off is turned off or capabilities narrow.
    /// Ensures at least two supported modes remain selected (defaulting to ANC + Transparency).
    /// </summary>
    public static StemModes EnforceConstraints(StemModes current, DeviceCapabilities caps, bool allowOff)
    {
        StemModes supported = GetSupportedMask(caps, allowOff);
        StemModes filtered = current & supported;
        if (BitOperations.PopCount((uint)filtered) >= 2)
            return filtered;

        StemModes preferred = (StemModes.NoiseCancellation | StemModes.Transparency) & supported;
        if (BitOperations.PopCount((uint)preferred) >= 2)
            return preferred;

        return supported;
    }
}

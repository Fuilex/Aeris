using Aeris.Core.Models;

namespace Aeris.Core.Services;

public static class AirPodsModelResolver
{
    /// <summary>
    /// Resolves ONLY the hardware-detected model (ignoring manual visual overrides) so artwork overrides
    /// never unlock unsupported hardware commands (W18).
    /// </summary>
    public static AirPodsModel ResolveHardwareOnly(
        ushort? vendorId,
        ushort? productId,
        AirPodsModel? bleContinuityModel,
        string? friendlyName) =>
        Resolve(null, vendorId, productId, bleContinuityModel, friendlyName, overrides: null).Model;

    public static (AirPodsModel Model, bool IsManualOverride) Resolve(
        string? bluetoothAddress,
        ushort? vendorId,
        ushort? productId,
        AirPodsModel? bleContinuityModel,
        string? friendlyName,
        IReadOnlyDictionary<string, DeviceVisualOverride>? overrides = null)
    {
        // Priority 1: Explicit user manual override per BT MAC address
        if (!string.IsNullOrWhiteSpace(bluetoothAddress) &&
            overrides is not null &&
            overrides.TryGetValue(bluetoothAddress, out var ov) &&
            ov.Model.HasValue &&
            ov.Model.Value != AirPodsModel.Unknown)
        {
            return (ov.Model.Value, true);
        }

        // Priority 2: Confirmed hardware Vendor ID + Product ID from PnP / CfgMgr32
        if (vendorId == AirPodsModelCatalog.AppleVendorId &&
            productId.HasValue &&
            AirPodsModelCatalog.TryGetByProductId(productId.Value, out var pidInfo))
        {
            return (pidInfo.Model, false);
        }

        // Priority 3: Apple Continuity BLE advertisement Model ID
        if (bleContinuityModel.HasValue && bleContinuityModel.Value != AirPodsModel.Unknown)
        {
            return (bleContinuityModel.Value, false);
        }

        // Priority 4: Conservative name fallback ONLY when hardware identifiers are unavailable
        if (!string.IsNullOrWhiteSpace(friendlyName))
        {
            string n = friendlyName.ToLowerInvariant();
            if (n.Contains("airpods max 2")) return (AirPodsModel.AirPodsMax2, false);
            if (n.Contains("airpods max")) return (AirPodsModel.AirPodsMax, false);
            if (n.Contains("airpods pro 3")) return (AirPodsModel.AirPodsPro3, false);
            if (n.Contains("airpods pro 2")) return (AirPodsModel.AirPodsPro2UsbC, false);
            if (n.Contains("airpods pro")) return (AirPodsModel.AirPodsPro1, false);
            if (n.Contains("airpods 5")) return (AirPodsModel.AirPods5, false);
            if (n.Contains("airpods 4")) return (AirPodsModel.AirPods4, false);
            if (n.Contains("airpods 3")) return (AirPodsModel.AirPods3, false);
            if (n.Contains("airpods 2")) return (AirPodsModel.AirPods2, false);
            if (n.Contains("airpods")) return (AirPodsModel.AirPods2, false);
        }

        return (AirPodsModel.Unknown, false);
    }

    public static AirPodsColor ResolveColor(
        string? bluetoothAddress,
        AirPodsModel model,
        AirPodsColor? bleDetectedColor,
        IReadOnlyDictionary<string, DeviceVisualOverride>? overrides = null)
    {
        if (!string.IsNullOrWhiteSpace(bluetoothAddress) &&
            overrides is not null &&
            overrides.TryGetValue(bluetoothAddress, out var ov) &&
            ov.Color.HasValue)
        {
            return ov.Color.Value;
        }

        if (model is AirPodsModel.AirPodsMax or AirPodsModel.AirPodsMaxUsbC or AirPodsModel.AirPodsMax2)
        {
            if (bleDetectedColor.HasValue)
                return bleDetectedColor.Value;
            return model == AirPodsModel.AirPodsMaxUsbC ? AirPodsColor.Midnight : AirPodsColor.SpaceGray;
        }

        return AirPodsColor.White;
    }
}

using Aeris.Core.Models;

namespace Aeris.Core.Services;

public static class DeviceCapabilitiesService
{
    public static DeviceCapabilities GetCapabilities(AirPodsModel model) => model switch
    {
        AirPodsModel.AirPods1 => new DeviceCapabilities
        {
            SupportsEarDetection = true,
            HasChargingCase = true
        },
        AirPodsModel.AirPods2 => new DeviceCapabilities
        {
            SupportsEarDetection = true,
            HasChargingCase = true
        },
        AirPodsModel.AirPods3 => new DeviceCapabilities
        {
            SupportsEarDetection = true,
            HasChargingCase = true,
            SupportsPressSpeed = true,
            SupportsHoldDuration = true,
            SupportsToneVolume = true
        },
        AirPodsModel.AirPods4 => new DeviceCapabilities
        {
            SupportsEarDetection = true,
            HasChargingCase = true,
            SupportsPersonalizedVolume = true,
            SupportsPressSpeed = true,
            SupportsHoldDuration = true,
            SupportsToneVolume = true,
            SupportsCustomEq = true
        },
        AirPodsModel.AirPods4Anc => new DeviceCapabilities
        {
            SupportsNoiseCancellation = true,
            SupportsTransparency = true,
            SupportsAdaptive = true,
            SupportsOffMode = true,
            RequiresAllowOffSetting = true,
            SupportsConversationAwareness = true,
            SupportsPersonalizedVolume = true,
            SupportsEarDetection = true,
            HasChargingCase = true,
            SupportsPressHoldConfig = true,
            SupportsPressSpeed = true,
            SupportsHoldDuration = true,
            SupportsStemModes = true,
            SupportsOneBudAnc = true,
            SupportsToneVolume = true,
            SupportsCustomEq = true
        },
        AirPodsModel.AirPodsPro1 => new DeviceCapabilities
        {
            SupportsNoiseCancellation = true,
            SupportsTransparency = true,
            SupportsAdaptive = false,
            SupportsOffMode = true,
            RequiresAllowOffSetting = false,
            SupportsEarDetection = true,
            HasChargingCase = true,
            SupportsPressHoldConfig = true,
            SupportsPressSpeed = true,
            SupportsHoldDuration = true,
            SupportsStemModes = true,
            SupportsOneBudAnc = true,
            SupportsToneVolume = true
        },
        AirPodsModel.AirPodsPro2 or AirPodsModel.AirPodsPro2UsbC => new DeviceCapabilities
        {
            SupportsNoiseCancellation = true,
            SupportsTransparency = true,
            SupportsAdaptive = true,
            SupportsOffMode = true,
            RequiresAllowOffSetting = true,
            SupportsConversationAwareness = true,
            SupportsPersonalizedVolume = true,
            SupportsEarDetection = true,
            HasChargingCase = true,
            SupportsPressHoldConfig = true,
            SupportsPressSpeed = true,
            SupportsHoldDuration = true,
            SupportsStemModes = true,
            SupportsOneBudAnc = true,
            SupportsToneVolume = true,
            SupportsCustomEq = true
        },
        AirPodsModel.AirPodsPro3 => new DeviceCapabilities
        {
            SupportsNoiseCancellation = true,
            SupportsTransparency = true,
            SupportsAdaptive = true,
            SupportsOffMode = true,
            RequiresAllowOffSetting = true,
            SupportsConversationAwareness = true,
            SupportsPersonalizedVolume = true,
            SupportsEarDetection = true,
            HasChargingCase = true,
            SupportsPressHoldConfig = true,
            SupportsPressSpeed = true,
            SupportsHoldDuration = true,
            SupportsStemModes = true,
            SupportsOneBudAnc = true,
            SupportsToneVolume = true,
            SupportsCustomEq = true
        },
        AirPodsModel.AirPodsMax => new DeviceCapabilities
        {
            SupportsNoiseCancellation = true,
            SupportsTransparency = true,
            SupportsAdaptive = false,
            SupportsOffMode = true,
            RequiresAllowOffSetting = false,
            SupportsEarDetection = true,
            IsOverEarSingleBattery = true,
            HasChargingCase = false,
            SupportsMicrophoneSelection = false,
            SupportsPressHoldConfig = true,
            SupportsPressSpeed = true,
            SupportsHoldDuration = true,
            SupportsStemModes = true,
            SupportsToneVolume = true,
            UsesHeadControlButton = true
        },
        AirPodsModel.AirPodsMaxUsbC => new DeviceCapabilities
        {
            SupportsNoiseCancellation = true,
            SupportsTransparency = true,
            SupportsAdaptive = false,
            SupportsOffMode = true,
            RequiresAllowOffSetting = false,
            SupportsEarDetection = true,
            IsOverEarSingleBattery = true,
            HasChargingCase = false,
            SupportsMicrophoneSelection = false,
            SupportsPressHoldConfig = true,
            SupportsPressSpeed = true,
            SupportsHoldDuration = true,
            SupportsStemModes = true,
            SupportsToneVolume = true,
            UsesHeadControlButton = true,
            SupportsCustomEq = true
        },
        _ => new DeviceCapabilities
        {
            SupportsEarDetection = true,
            HasChargingCase = true
        }
    };

    /// <summary>
    /// Evaluates whether hardware Custom EQ (iOS 27 AACP opcode 0x63) is supported for the given
    /// model, firmware, and live AAP session state.
    /// </summary>
    public static CustomEqSupportStatus EvaluateCustomEqSupport(
        AirPodsModel model,
        string? firmwareVersion,
        bool hasReceivedHardwareEq,
        bool isAapConnected,
        bool isDemoData = false)
    {
        var caps = GetCapabilities(model);
        if (!caps.SupportsCustomEq)
            return CustomEqSupportStatus.UnsupportedModel;

        if (isDemoData)
            return isAapConnected ? CustomEqSupportStatus.Supported : CustomEqSupportStatus.AapChannelRequired;

        if (!isAapConnected)
            return CustomEqSupportStatus.AapChannelRequired;

        if (hasReceivedHardwareEq)
            return CustomEqSupportStatus.Supported;

        // Hardware Custom EQ was introduced with iOS 27-era AirPods firmware (major >= 8 / 9+).
        // When pods haven't pushed opcode 0x63 yet, still allow sending while signaling unconfirmed firmware.
        if (TryParseFirmwareMajor(firmwareVersion, out int major) && major >= 8)
            return CustomEqSupportStatus.Supported;

        return CustomEqSupportStatus.FirmwareUnconfirmed;
    }

    public static bool TryParseFirmwareMajor(string? firmwareVersion, out int major)
    {
        major = 0;
        if (string.IsNullOrWhiteSpace(firmwareVersion))
            return false;

        string trimmed = firmwareVersion.Trim();
        int len = 0;
        while (len < trimmed.Length && char.IsDigit(trimmed[len]))
            len++;

        return len > 0 && int.TryParse(trimmed[..len], out major);
    }
}

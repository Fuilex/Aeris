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
            SupportsCustomEq = true,
            SupportsStereoMic = true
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
            SupportsCustomEq = true,
            SupportsStereoMic = true
        },
        AirPodsModel.AirPods5 => new DeviceCapabilities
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
            SupportsCustomEq = true,
            SupportsStereoMic = true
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
            SupportsCustomEq = true,
            SupportsHearingAid = true,
            SupportsMediaAssist = true,
            SupportsStereoMic = true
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
            SupportsCustomEq = true,
            SupportsHearingAid = true,
            SupportsMediaAssist = true,
            SupportsHeartRate = true,
            SupportsStereoMic = true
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
        AirPodsModel.AirPodsMax2 => new DeviceCapabilities
        {
            SupportsNoiseCancellation = true,
            SupportsTransparency = true,
            SupportsAdaptive = true,
            SupportsOffMode = true,
            RequiresAllowOffSetting = false,
            SupportsConversationAwareness = true,
            SupportsPersonalizedVolume = true,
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
            SupportsCustomEq = true,
            SupportsStereoMic = true
        },
        _ => new DeviceCapabilities
        {
            SupportsEarDetection = true,
            HasChargingCase = true
        }
    };

    /// <summary>
    /// Resolves capabilities strictly from the hardware-detected model when known, so manual visual/artwork
    /// overrides NEVER enable hardware commands unsupported by the physical headset (W18).
    /// </summary>
    public static DeviceCapabilities ResolveHardwareCapabilities(AirPodsModel hardwareModel, AirPodsModel displayModel) =>
        GetCapabilities(hardwareModel != AirPodsModel.Unknown ? hardwareModel : displayModel);

    /// <summary>
    /// Evaluates whether hardware Custom EQ (iOS 27 AACP opcode 0x63) is supported for the given
    /// model, firmware, and live AAP session state.
    /// Separates directly confirmed 0x63 packets (<see cref="CustomEqSupportStatus.Supported"/>) from the
    /// firmware major >= 8 hypothesis (<see cref="CustomEqSupportStatus.FirmwareHypothesis"/>) (W18).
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

        // Hardware Custom EQ hypothesis: iOS 27-era AirPods firmware major >= 8, not yet confirmed by an inbound 0x63 packet.
        if (TryParseFirmwareMajor(firmwareVersion, out int major) && major >= 8)
            return CustomEqSupportStatus.FirmwareHypothesis;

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

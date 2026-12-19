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
            HasChargingCase = true
        },
        AirPodsModel.AirPods4 => new DeviceCapabilities
        {
            SupportsEarDetection = true,
            HasChargingCase = true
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
            SupportsPressHoldConfig = true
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
            SupportsPressHoldConfig = true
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
            SupportsPressHoldConfig = true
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
            SupportsPressHoldConfig = true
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
            SupportsPressHoldConfig = true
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
            SupportsPressHoldConfig = true
        },
        _ => new DeviceCapabilities
        {
            SupportsEarDetection = true,
            HasChargingCase = true
        }
    };
}

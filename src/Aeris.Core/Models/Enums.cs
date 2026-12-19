namespace Aeris.Core.Models;

public enum AirPodsModel
{
    Unknown = 0,
    AirPods1,
    AirPods2,
    AirPods3,
    AirPods4,
    AirPods4Anc,
    AirPodsPro1,
    AirPodsPro2,
    AirPodsPro2UsbC,
    AirPodsPro3,
    AirPodsMax,
    AirPodsMaxUsbC
}

public enum AirPodsColor
{
    White = 0,
    SpaceGray,
    Silver,
    SkyBlue,
    Green,
    Pink,
    Midnight,
    Starlight,
    Blue,
    Purple,
    Orange
}

public enum ListeningMode
{
    Off = 1,
    NoiseCancellation = 2,
    Transparency = 3,
    Adaptive = 4
}

public enum EarDetectionState
{
    Unknown = 0,
    InEar = 1,
    OutOfEar = 2,
    InCase = 3
}

public enum BatteryDataSource
{
    None = 0,
    WindowsHfp = 1,
    BleContinuity = 2,
    Aacp = 3
}

public enum MicrophoneMode
{
    Automatic = 0,
    AlwaysRight = 1,
    AlwaysLeft = 2
}

public enum PressHoldAction
{
    NoiseControl = 0,
    Siri = 1
}

public enum AppThemePreference
{
    System = 0,
    Light = 1,
    Dark = 2
}

public enum DriverIntegrationStatus
{
    NotInstalled = 0,
    AvailableDisconnected = 1,
    Connected = 2,
    Error = 3
}

public enum AerisServiceStatus
{
    NotInstalled = 0,
    Stopped = 1,
    Starting = 2,
    Running = 3,
    NativeGuard = 4,
    Unsupported = 5,
    RestartRequired = 6
}

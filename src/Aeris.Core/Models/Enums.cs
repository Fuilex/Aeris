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
    AirPodsMaxUsbC,
    AirPods5,
    AirPodsMax2
}

public enum UpdateChannel
{
    Stable = 0,
    Beta = 1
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

public enum EarPauseMode
{
    /// <summary>Preserves v2.3 default: pauses only when both buds are removed (or over-ear removed).</summary>
    OnBothBudsRemoved = 0,
    /// <summary>Pauses as soon as either bud is removed from the ear.</summary>
    OnOneBudRemoved = 1,
    /// <summary>Pauses when the specifically selected bud is removed.</summary>
    OnSelectedBudRemoved = 2
}

public enum PreferredBudSide
{
    Either = 0,
    Left = 1,
    Right = 2
}

public enum SettingSyncStatus
{
    Unknown = 0,
    Pending = 1,
    Confirmed = 2,
    SentUnconfirmed = 3,
    Failed = 4
}

public enum ConversationEpisodeState
{
    Idle = 0,
    Ducking = 1,
    Ducked = 2,
    Recovering = 3,
    Restoring = 4,
    SuppressedByUser = 5
}

public enum ConversationActionMode
{
    DuckAllMedia = 0,
    DuckMusicOnly = 1,
    DuckSelectedApps = 2,
    PauseMedia = 3,
    HardwareOnly = 4
}

/// <summary>Stem/button double-press speed (AACP control 0x09 id 0x17).</summary>
public enum PressSpeed : byte
{
    Default = 0,
    Slower = 1,
    Slowest = 2
}

/// <summary>Stem/button press-and-hold duration (AACP control 0x09 id 0x18).</summary>
public enum HoldDuration : byte
{
    Default = 0,
    Shorter = 1,
    Shortest = 2
}

/// <summary>
/// Listening modes cycled by pressing and holding the stem/button (AACP control 0x09 id 0x1A bitmask).
/// At least two supported modes must be enabled. Distinct from opcode 0x001A (Rename).
/// </summary>
[Flags]
public enum StemModes : byte
{
    None = 0,
    Off = 0x01,
    NoiseCancellation = 0x02,
    Transparency = 0x04,
    Adaptive = 0x08
}

[Flags]
public enum PairConnectionStage
{
    None = 0,
    Nearby = 1 << 0,
    Paired = 1 << 1,
    Connected = 1 << 2,
    AudioActive = 1 << 3,
    ControlActive = 1 << 4
}

public enum HotkeyActionKind
{
    CycleListeningMode = 0,
    PreviousListeningMode = 1,
    ModeOff = 2,
    ModeTransparency = 3,
    ModeAdaptive = 4,
    ModeNoiseCancellation = 5,
    HoldTransparency = 6,
    ToggleConversationAwareness = 7,
    ToggleMute = 8,
    ToggleMicMute = 9,
    ToggleConnect = 10,
    ConnectLast = 11,
    DisconnectActive = 12,
    ToggleWindow = 13,
    CycleMicMode = 14,
    ToggleMixer = 15,
    ToggleLowAudioLatency = 16,
    ToggleLowMicLatency = 17,
    ToggleHandsFree = 18,
    ToggleHearingAid = 19,
    ToggleMediaAssist = 20
}

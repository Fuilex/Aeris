using Aeris.Core.Models;

namespace Aeris.Core.Protocol;

/// <summary>
/// Clean-room Apple Accessory Control Protocol (AACP / AAP) packet builder for L2CAP PSM 0x1001.
/// Derived solely from publicly documented protocol opcodes and layouts.
/// </summary>
public static class AacpPacketBuilder
{
    public const ushort L2capPsm = 0x1001;

    public const ushort OpcodeBattery = 0x0004;
    public const ushort OpcodeEarDetection = 0x0006;
    public const ushort OpcodeBudRole = 0x0008;
    public const ushort OpcodeControlCommand = 0x0009;
    public const ushort OpcodeRequestNotifications = 0x000F;
    public const ushort OpcodeMetadata = 0x001D;
    public const ushort OpcodeEqFeatureEnable = 0x0029;
    public const ushort OpcodeFeatureFlags = 0x004D;
    public const ushort OpcodeCustomEq = 0x0063;

    public const byte CmdMicMode = 0x01;
    public const byte CmdEarDetectionConfig = 0x0A;
    public const byte CmdListeningMode = 0x0D;
    public const byte CmdPressHoldMode = 0x16;
    public const byte CmdStemModes = 0x1A;
    public const byte CmdOneBudAnc = 0x1B;
    public const byte CmdPersonalizedVolume = 0x26;
    public const byte CmdConversationAwareness = 0x28;
    public const byte CmdAllowOffOption = 0x34;

    public static byte[] BuildHandshake() =>
    [
        0x00, 0x00, 0x04, 0x00,
        0x01, 0x00, 0x02, 0x00,
        0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00
    ];

    /// <summary>Enables extended AirPods features (Adaptive Audio, Conversation Awareness, Personalized Volume, Allow Off).</summary>
    public static byte[] BuildFeatureFlags() =>
    [
        0x04, 0x00, 0x04, 0x00,
        0x4D, 0x00,
        0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    ];

    public static byte[] BuildRequestNotifications(bool earDetectionEnabled = true) =>
    [
        0x04, 0x00, 0x04, 0x00,
        0x0F, 0x00,
        0xFF, 0xFF, earDetectionEnabled ? (byte)0xFF : (byte)0xFD, 0xFF
    ];

    public static byte[] BuildControlCommand(byte identifier, byte data1, byte data2 = 0x00, byte data3 = 0x00, byte data4 = 0x00) =>
    [
        0x04, 0x00, 0x04, 0x00,
        0x09, 0x00,
        identifier,
        data1, data2, data3, data4
    ];

    public static byte[] BuildSetListeningMode(ListeningMode mode) =>
        BuildControlCommand(CmdListeningMode, (byte)mode);

    public static byte[] BuildSetAllowOffOption(bool allowOff) =>
        BuildControlCommand(CmdAllowOffOption, allowOff ? (byte)0x01 : (byte)0x02);

    public static byte[] BuildSetConversationAwareness(bool enabled) =>
        BuildControlCommand(CmdConversationAwareness, enabled ? (byte)0x01 : (byte)0x02);

    public static byte[] BuildSetPersonalizedVolume(bool enabled) =>
        BuildControlCommand(CmdPersonalizedVolume, enabled ? (byte)0x01 : (byte)0x02);

    public static byte[] BuildSetEarDetection(bool enabled) =>
        BuildControlCommand(CmdEarDetectionConfig, enabled ? (byte)0x01 : (byte)0x02);

    public static byte[] BuildSetMicrophoneMode(MicrophoneMode mode) =>
        BuildControlCommand(CmdMicMode, (byte)mode);

    public static byte[] BuildSetOneBudAnc(bool enabled) =>
        BuildControlCommand(CmdOneBudAnc, enabled ? (byte)0x01 : (byte)0x02);

    /// <summary>
    /// Enables hardware Custom EQ writes on AirPods (raw AACP opcode 0x29).
    /// Must be sent as a raw data packet (never wrapped inside control command 0x09)
    /// right after RequestNotifications during the AACP handshake.
    /// </summary>
    public static byte[] BuildEqFeatureEnable() =>
    [
        0x04, 0x00, 0x04, 0x00,
        0x29, 0x00,
        0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF
    ];

    /// <summary>
    /// Builds the 13-byte AACP Custom EQ frame (opcode 0x63) written directly to AirPods memory.
    /// </summary>
    public static byte[] BuildSetCustomEq(CustomEqSettings settings) =>
        settings.ToPacket();

    public static byte[] BuildSetCustomEq(bool customEnabled, int low, int mid, int high) =>
        new CustomEqSettings(
            customEnabled ? CustomEqMode.Custom : CustomEqMode.Recommended,
            low,
            mid,
            high).ToPacket();
}

using System.Text;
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
    public const ushort OpcodeHeartRate = 0x0017;
    public const ushort OpcodeRename = 0x001A;
    public const ushort OpcodeMetadata = 0x001D;
    public const ushort OpcodeEqFeatureEnable = 0x0029;
    public const ushort OpcodeConversationLevel = 0x004B;
    public const ushort OpcodeFeatureFlags = 0x004D;
    public const ushort OpcodeMediaAssist = 0x0053;
    public const ushort OpcodeCustomEq = 0x0063;

    public const int MediaAssistRecordLength = 140;
    public const int MediaAssistCallsOffset = 10;
    public const int MediaAssistMediaOffset = 11;

    public const byte HeartRateService = 0x54;
    public const byte HeartRateLegacyService = 0x13;

    public const byte CmdMicMode = 0x01;
    public const byte CmdEarDetectionConfig = 0x0A;
    public const byte CmdListeningMode = 0x0D;
    public const byte CmdPressHoldMode = 0x16;
    public const byte CmdPressSpeed = 0x17;
    public const byte CmdHoldDuration = 0x18;
    public const byte CmdStemModes = 0x1A;
    public const byte CmdOneBudAnc = 0x1B;
    public const byte CmdChimeVolume = 0x1F;
    public const byte CmdPersonalizedVolume = 0x26;
    public const byte CmdConversationAwareness = 0x28;
    public const byte CmdHearingAid = 0x2C;
    public const byte CmdAutoAncStrength = 0x2E;
    public const byte CmdHeartRateState = 0x30;
    public const byte CmdHearingAssist = 0x33;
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

    /// <summary>Stem/button double-press speed (0x09 id 0x17: 0=Default, 1=Slower, 2=Slowest).</summary>
    public static byte[] BuildSetPressSpeed(PressSpeed speed) =>
        BuildControlCommand(CmdPressSpeed, (byte)speed);

    /// <summary>Stem/button press-and-hold duration (0x09 id 0x18: 0=Default, 1=Shorter, 2=Shortest).</summary>
    public static byte[] BuildSetHoldDuration(HoldDuration duration) =>
        BuildControlCommand(CmdHoldDuration, (byte)duration);

    /// <summary>
    /// Stem/button press-and-hold cycle bitmask (0x09 id 0x1A: Off=1, ANC=2, Transparency=4, Adaptive=8).
    /// Distinct from opcode 0x001A (Rename). Requires at least two valid mode bits.
    /// </summary>
    public static byte[] BuildSetStemModes(StemModes modes)
    {
        if (!IsValidStemModes(modes))
            throw new ArgumentOutOfRangeException(nameof(modes), "Stem cycle requires at least two valid listening modes.");
        return BuildControlCommand(CmdStemModes, (byte)modes);
    }

    public static bool IsValidStemModes(StemModes modes)
    {
        const StemModes allowedMask = StemModes.Off | StemModes.NoiseCancellation | StemModes.Transparency | StemModes.Adaptive;
        if ((modes & ~allowedMask) != 0)
            return false;
        return System.Numerics.BitOperations.PopCount((uint)modes) >= 2;
    }

    public static byte[] BuildSetOneBudAnc(bool enabled) =>
        BuildControlCommand(CmdOneBudAnc, enabled ? (byte)0x01 : (byte)0x02);

    /// <summary>Adaptive Audio noise control level (0 = Less Noise, 50 = Default, 100 = More Noise).</summary>
    public static byte[] BuildSetAdaptiveNoiseStrength(int level0To100) =>
        BuildControlCommand(CmdAutoAncStrength, (byte)Math.Clamp(level0To100, 0, 100));

    /// <summary>AirPods system chimes / tone volume (0..100). Byte 8 is 0x50 per live Apple captures / WPods Aap.ToneVolume.</summary>
    public static byte[] BuildSetChimeVolume(int level0To100) =>
        BuildControlCommand(CmdChimeVolume, (byte)Math.Clamp(level0To100, 0, 100), 0x50);

    /// <summary>Writes a new UTF-8 device name directly to AirPods memory (AACP opcode 0x001A).</summary>
    public static byte[] BuildRenameDevice(string newName)
    {
        string trimmed = (newName ?? string.Empty).Trim();
        byte[] nameBytes = Encoding.UTF8.GetBytes(trimmed);
        if (nameBytes.Length > 64)
            nameBytes = nameBytes[..64];

        var packet = new byte[9 + nameBytes.Length];
        packet[0] = 0x04;
        packet[1] = 0x00;
        packet[2] = 0x04;
        packet[3] = 0x00;
        packet[4] = (byte)(OpcodeRename & 0xFF);
        packet[5] = (byte)((OpcodeRename >> 8) & 0xFF);
        packet[6] = 0x01;
        packet[7] = (byte)nameBytes.Length;
        packet[8] = 0x00;
        Buffer.BlockCopy(nameBytes, 0, packet, 9, nameBytes.Length);
        return packet;
    }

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

    // ---- W19: Hearing Aid (0x2C / 0x33) & Media Assist (0x53) ----

    /// <summary>0x2C: byte 7 = enrolled (0x01), byte 8 = enabled (0x01 on / 0x02 off). Only send when enrolled.</summary>
    public static byte[] BuildSetHearingAid(bool enabled) =>
        BuildControlCommand(CmdHearingAid, 0x01, enabled ? (byte)0x01 : (byte)0x02);

    /// <summary>0x33: Hearing Assist master toggle (0x01 on / 0x02 off).</summary>
    public static byte[] BuildSetHearingAssist(bool enabled) =>
        BuildControlCommand(CmdHearingAssist, enabled ? (byte)0x01 : (byte)0x02);

    public static bool IsValidMediaAssistRecord(ReadOnlySpan<byte> frame) =>
        frame.Length == MediaAssistRecordLength &&
        frame[0] == 0x04 && frame[1] == 0x00 && frame[2] == 0x04 && frame[3] == 0x00 &&
        frame[4] == 0x53 && frame[5] == 0x00 &&
        frame[6] == 0x84 && frame[7] == 0x00 && frame[8] == 0x02 &&
        frame[9] <= 2 && frame[MediaAssistCallsOffset] <= 2 && frame[MediaAssistMediaOffset] <= 2;

    /// <summary>
    /// Safe Media Assist write (W19): clones an already-reported 140-byte enrolled PME record and mutates ONLY
    /// bytes 10 (calls) and 11 (media). Never creates or alters audiogram curves.
    /// </summary>
    public static byte[] BuildSetMediaAssist(ReadOnlySpan<byte> reportedRecord, bool callsEnabled, bool mediaEnabled)
    {
        if (!IsValidMediaAssistRecord(reportedRecord) || reportedRecord[9] != 0x01)
            throw new InvalidOperationException("Media Assist writes require a valid, already-enrolled 140-byte 0x53 record from the AirPods.");

        byte[] packet = reportedRecord.ToArray();
        packet[MediaAssistCallsOffset] = callsEnabled ? (byte)0x01 : (byte)0x02;
        packet[MediaAssistMediaOffset] = mediaEnabled ? (byte)0x01 : (byte)0x02;
        return packet;
    }

    // ---- W20: AirPods Pro 3 Heart Rate (0x17 RTBuddy + 0x30) ----

    public static byte[] BuildHeartRateConnectService0() =>
        [0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

    public static byte[] BuildHeartRateCapabilitiesService0() =>
        [0x04, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00];

    public static byte[] BuildHeartRateConnectService4() =>
        [0x00, 0x00, 0x04, 0x00, 0x01, 0x00, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

    public static byte[] BuildHeartRateCapabilitiesService4() =>
        [0x04, 0x00, 0x04, 0x00, 0x01, 0x00, 0x00];

    public static byte[] BuildHeartRatePower(bool on) =>
        BuildControlCommand(CmdHeartRateState, on ? (byte)0x01 : (byte)0x02);

    public static byte[] BuildHeartRateStream(byte sequence, byte service, uint periodUs) =>
    [
        0x04, 0x00, 0x04, 0x00, 0x17, 0x00, 0x00, 0x00, 0x10, 0x00, 0x11, 0x00,
        0x08, (byte)(sequence & 0x7F), 0x10, 0x02, 0x42, 0x0B, 0x08, service, 0x10, 0x02, 0x1A, 0x05, 0x01,
        (byte)periodUs, (byte)(periodUs >> 8), (byte)(periodUs >> 16), (byte)(periodUs >> 24),
    ];
}

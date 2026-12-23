using System.Text;
using Aeris.Core.Models;

namespace Aeris.Core.Protocol;

public sealed record AacpBatteryEntry(byte ComponentType, int Percent, byte ChargingState);

public abstract record AacpParsedEvent
{
    public sealed record BatteryReport(IReadOnlyList<AacpBatteryEntry> Entries) : AacpParsedEvent;
    public sealed record EarDetectionReport(EarDetectionState Primary, EarDetectionState Secondary, bool PrimaryTransitional = false, bool SecondaryTransitional = false) : AacpParsedEvent;
    public sealed record BudRoleChanged(bool LeftIsPrimary) : AacpParsedEvent;
    public sealed record ListeningModeChanged(ListeningMode Mode) : AacpParsedEvent;
    public sealed record AllowOffChanged(bool Allowed) : AacpParsedEvent;
    public sealed record ConversationAwarenessChanged(bool Enabled) : AacpParsedEvent;
    public sealed record ConversationLevelChanged(byte Level) : AacpParsedEvent;
    public sealed record EarDetectionSettingChanged(bool Enabled) : AacpParsedEvent;
    public sealed record PersonalizedVolumeChanged(bool Enabled) : AacpParsedEvent;
    public sealed record OneBudAncChanged(bool Enabled) : AacpParsedEvent;
    public sealed record AdaptiveNoiseStrengthChanged(int Level) : AacpParsedEvent;
    public sealed record ChimeVolumeChanged(int Level) : AacpParsedEvent;
    public sealed record MicrophoneModeChanged(MicrophoneMode Mode) : AacpParsedEvent;
    public sealed record PressSpeedChanged(PressSpeed Speed) : AacpParsedEvent;
    public sealed record HoldDurationChanged(HoldDuration Duration) : AacpParsedEvent;
    public sealed record StemModesChanged(StemModes Modes) : AacpParsedEvent;
    public sealed record MetadataReceived(string? ModelName, string? FirmwareVersion, string? SerialNumber, string? DeviceName = null) : AacpParsedEvent;
    public sealed record CustomEqReceived(CustomEqSettings Settings) : AacpParsedEvent;
    public sealed record HearingAidChanged(bool Enrolled, bool Enabled) : AacpParsedEvent;
    public sealed record HearingAssistChanged(bool Enabled) : AacpParsedEvent;
    public sealed record MediaAssistRecordReceived(bool Enrolled, bool CallsEnabled, bool MediaEnabled, byte[] RawRecord) : AacpParsedEvent;
    public sealed record HeartRateStateChanged(byte State) : AacpParsedEvent;
    public sealed record HeartRateReadingReceived(byte Bpm, byte Confidence, DateTimeOffset ReceivedAtUtc) : AacpParsedEvent;
}

public static class AacpPacketParser
{
    public const byte ComponentSingle = 0x01;
    public const byte ComponentRight = 0x02;
    public const byte ComponentLeft = 0x04;
    public const byte ComponentCase = 0x08;

    public const byte ChargeCharging = 0x01;
    public const byte ChargeChargingAlt = 0x05;
    public const byte ChargeDischarging = 0x02;
    public const byte ChargeDisconnected = 0x04;

    public static bool IsChargingStatus(byte status) => status is ChargeCharging or ChargeChargingAlt;

    public static bool TryParse(ReadOnlySpan<byte> frame, out AacpParsedEvent? parsed)
    {
        parsed = null;

        // Standard AACP frame header: 04 00 04 00 <opcode_lo> <opcode_hi> <payload...>
        if (frame.Length < 6)
            return false;

        if (frame[0] != 0x04 || frame[1] != 0x00 || frame[2] != 0x04 || frame[3] != 0x00)
            return false;

        ushort opcode = (ushort)(frame[4] | (frame[5] << 8));
        ReadOnlySpan<byte> payload = frame.Slice(6);

        return opcode switch
        {
            AacpPacketBuilder.OpcodeBattery => TryParseBattery(payload, out parsed),
            AacpPacketBuilder.OpcodeEarDetection => TryParseEarDetection(payload, out parsed),
            AacpPacketBuilder.OpcodeBudRole => TryParseBudRole(payload, out parsed),
            AacpPacketBuilder.OpcodeControlCommand => TryParseControl(payload, out parsed),
            AacpPacketBuilder.OpcodeMetadata => TryParseMetadata(payload, out parsed),
            AacpPacketBuilder.OpcodeConversationLevel => TryParseConversationLevel(payload, out parsed),
            AacpPacketBuilder.OpcodeCustomEq => TryParseCustomEq(payload, out parsed),
            AacpPacketBuilder.OpcodeMediaAssist => TryParseMediaAssist(frame, out parsed),
            AacpPacketBuilder.OpcodeHeartRate => TryParseHeartRate(frame, out parsed),
            _ => false
        };
    }

    private static bool TryParseBudRole(ReadOnlySpan<byte> payload, out AacpParsedEvent? parsed)
    {
        parsed = null;
        if (payload.Length < 1 || payload[0] is not (0x01 or 0x02))
            return false;

        parsed = new AacpParsedEvent.BudRoleChanged(payload[0] == 0x01);
        return true;
    }

    private static bool TryParseBattery(ReadOnlySpan<byte> payload, out AacpParsedEvent? parsed)
    {
        parsed = null;
        if (payload.Length < 1)
            return false;

        int count = payload[0];
        // Each entry is 5 bytes: [type, 0x01, level, status, 0x01]
        if (count == 0 || payload.Length < 1 + count * 5)
            return false;

        var entries = new List<AacpBatteryEntry>(count);
        for (int i = 0; i < count; i++)
        {
            int offset = 1 + i * 5;
            byte type = payload[offset];
            int level = payload[offset + 2];
            byte status = payload[offset + 3];

            if (level == 0xFF || status == ChargeDisconnected)
                entries.Add(new AacpBatteryEntry(type, -1, ChargeDisconnected));
            else if (level is >= 0 and <= 100)
                entries.Add(new AacpBatteryEntry(type, level, IsChargingStatus(status) ? ChargeCharging : status));
        }

        parsed = new AacpParsedEvent.BatteryReport(entries);
        return true;
    }

    private static bool TryParseEarDetection(ReadOnlySpan<byte> payload, out AacpParsedEvent? parsed)
    {
        parsed = null;
        if (payload.Length < 2)
            return false;

        static EarDetectionState Map(byte b) => b switch
        {
            0x00 => EarDetectionState.InEar,
            0x01 => EarDetectionState.OutOfEar,
            0x02 => EarDetectionState.InCase,
            _ => EarDetectionState.Unknown
        };

        // 0x04 = transitional ("bud in motion"): preserve previous state on caller side.
        parsed = new AacpParsedEvent.EarDetectionReport(
            Map(payload[0]),
            Map(payload[1]),
            PrimaryTransitional: payload[0] == 0x04,
            SecondaryTransitional: payload[1] == 0x04);
        return true;
    }

    private static bool TryParseControl(ReadOnlySpan<byte> payload, out AacpParsedEvent? parsed)
    {
        parsed = null;
        if (payload.Length < 2)
            return false;

        byte cmdId = payload[0];
        byte data1 = payload[1];

        switch (cmdId)
        {
            case AacpPacketBuilder.CmdListeningMode:
                if (data1 is >= 1 and <= 4)
                {
                    parsed = new AacpParsedEvent.ListeningModeChanged((ListeningMode)data1);
                    return true;
                }
                return false;

            case AacpPacketBuilder.CmdAllowOffOption:
                parsed = new AacpParsedEvent.AllowOffChanged(data1 == 0x01);
                return true;

            case AacpPacketBuilder.CmdConversationAwareness:
                parsed = new AacpParsedEvent.ConversationAwarenessChanged(data1 == 0x01);
                return true;

            case AacpPacketBuilder.CmdPersonalizedVolume:
                parsed = new AacpParsedEvent.PersonalizedVolumeChanged(data1 == 0x01);
                return true;

            case AacpPacketBuilder.CmdOneBudAnc:
                parsed = new AacpParsedEvent.OneBudAncChanged(data1 == 0x01);
                return true;

            case AacpPacketBuilder.CmdAutoAncStrength:
                if (data1 <= 100)
                {
                    parsed = new AacpParsedEvent.AdaptiveNoiseStrengthChanged(data1);
                    return true;
                }
                return false;

            case AacpPacketBuilder.CmdChimeVolume:
                if (data1 <= 100)
                {
                    parsed = new AacpParsedEvent.ChimeVolumeChanged(data1);
                    return true;
                }
                return false;

            case AacpPacketBuilder.CmdMicMode:
                if (data1 <= 2)
                {
                    parsed = new AacpParsedEvent.MicrophoneModeChanged((MicrophoneMode)data1);
                    return true;
                }
                return false;

            case AacpPacketBuilder.CmdPressSpeed:
                if (data1 <= 2)
                {
                    parsed = new AacpParsedEvent.PressSpeedChanged((PressSpeed)data1);
                    return true;
                }
                return false;

            case AacpPacketBuilder.CmdHoldDuration:
                if (data1 <= 2)
                {
                    parsed = new AacpParsedEvent.HoldDurationChanged((HoldDuration)data1);
                    return true;
                }
                return false;

            case AacpPacketBuilder.CmdStemModes:
                if (AacpPacketBuilder.IsValidStemModes((StemModes)data1))
                {
                    parsed = new AacpParsedEvent.StemModesChanged((StemModes)data1);
                    return true;
                }
                return false;

            case AacpPacketBuilder.CmdEarDetectionConfig:
                if (data1 is 0x01 or 0x02)
                {
                    parsed = new AacpParsedEvent.EarDetectionSettingChanged(data1 == 0x01);
                    return true;
                }
                return false;

            case AacpPacketBuilder.CmdHearingAid:
                if (payload.Length >= 3)
                {
                    parsed = new AacpParsedEvent.HearingAidChanged(payload[1] == 0x01, payload[2] == 0x01);
                    return true;
                }
                return false;

            case AacpPacketBuilder.CmdHearingAssist:
                if (data1 is 0x01 or 0x02)
                {
                    parsed = new AacpParsedEvent.HearingAssistChanged(data1 == 0x01);
                    return true;
                }
                return false;

            case AacpPacketBuilder.CmdHeartRateState:
                parsed = new AacpParsedEvent.HeartRateStateChanged(data1);
                return true;

            default:
                return false;
        }
    }

    private static bool TryParseMetadata(ReadOnlySpan<byte> payload, out AacpParsedEvent? parsed)
    {
        parsed = null;
        if (payload.Length < 4)
            return false;

        // Real Apple 0x1D frame has 5 header bytes after opcode (bytes 6..10), then null-terminated UTF-8 strings:
        // [0] device name, [1] model number (e.g. A3047), [2] manufacturer, [3] serial, [4+] firmware/versions.
        var tokens = new List<string>();
        int start = payload.Length >= 6 ? 5 : 0;
        // Fallback for test frames that put printable ASCII earlier than offset 5.
        if (start > 0 && payload[0] >= 0x20 && payload[0] <= 0x7E)
            start = 0;

        int cursor = start;
        while (cursor < payload.Length)
        {
            while (cursor < payload.Length && payload[cursor] == 0x00)
                cursor++;
            int tokenStart = cursor;
            while (cursor < payload.Length && payload[cursor] != 0x00)
                cursor++;
            if (cursor > tokenStart)
            {
                string s = Encoding.UTF8.GetString(payload.Slice(tokenStart, cursor - tokenStart)).Trim();
                // Keep valid printable strings (including Unicode/Cyrillic device names)
                if (s.Length >= 2 && s.All(c => !char.IsControl(c)))
                    tokens.Add(s);
            }
        }

        if (tokens.Count == 0)
            return false;

        string? modelNumber = tokens.FirstOrDefault(t =>
            t.Length == 5 && (t[0] == 'A' || t[0] == 'a') && char.IsDigit(t[1]) && char.IsDigit(t[2]) && char.IsDigit(t[3]) && char.IsDigit(t[4]));
        string? modelName = modelNumber ?? tokens.FirstOrDefault(t =>
            t.Contains("AirPods", StringComparison.OrdinalIgnoreCase) || t.StartsWith("A2", StringComparison.Ordinal) || t.StartsWith("A3", StringComparison.Ordinal));
        string? firmware = tokens.FirstOrDefault(t => t != modelNumber && t.Length >= 3 && t.Length <= 10 && char.IsDigit(t[0]) && t.Any(char.IsLetter));
        string? serial = tokens.FirstOrDefault(t => t.Length is 10 or 12 && t.All(char.IsLetterOrDigit) && t != modelName && t != modelNumber && t != firmware);
        string? deviceName = tokens.Count >= 1 && tokens[0] != modelNumber && tokens[0] != firmware && tokens[0] != serial ? tokens[0] : null;

        parsed = new AacpParsedEvent.MetadataReceived(modelName, firmware, serial, deviceName);
        return true;
    }

    /// <summary>
    /// Parses inbound AACP opcode 0x004B (Conversation Awareness live speech level).
    /// Full frame layout (observed in WPods): 04 00 04 00 4B 00 ?? ?? ?? &lt;level&gt; (min 10 bytes).
    /// After removing the 6-byte header, level is payload[3] in range 1..9:
    /// 1-2 = speaking started (lowest duck), 3-7 = recovery steps, 8-9 = normal / restore.
    /// </summary>
    public static bool TryParseConversationLevel(ReadOnlySpan<byte> payload, out AacpParsedEvent? parsed)
    {
        parsed = null;
        if (payload.Length < 4)
            return false;

        byte level = payload[3];
        if (level is < 1 or > 9)
            return false;

        parsed = new AacpParsedEvent.ConversationLevelChanged(level);
        return true;
    }

    /// <summary>
    /// Parses inbound AACP opcode 0x63 (CUSTOM_EQ):
    /// Payload after 6-byte header: [len_lo, len_hi, 0x01, state(1|2), low(0-100), mid(0-100), high(0-100)].
    /// </summary>
    public static bool TryParseCustomEq(ReadOnlySpan<byte> payload, out AacpParsedEvent? parsed)
    {
        parsed = null;
        if (payload.Length < 7)
            return false;

        byte rawState = payload[3];
        if (rawState is not ((byte)CustomEqMode.Recommended or (byte)CustomEqMode.Custom))
            return false;

        int low = Math.Clamp((int)payload[4], CustomEqSettings.MinBandValue, CustomEqSettings.MaxBandValue);
        int mid = Math.Clamp((int)payload[5], CustomEqSettings.MinBandValue, CustomEqSettings.MaxBandValue);
        int high = Math.Clamp((int)payload[6], CustomEqSettings.MinBandValue, CustomEqSettings.MaxBandValue);

        var eq = new CustomEqSettings((CustomEqMode)rawState, low, mid, high);
        parsed = new AacpParsedEvent.CustomEqReceived(eq);
        return true;
    }

    /// <summary>Parses a 140-byte Media Assist PME record (opcode 0x0053, W19).</summary>
    public static bool TryParseMediaAssist(ReadOnlySpan<byte> frame, out AacpParsedEvent? parsed)
    {
        parsed = null;
        if (!AacpPacketBuilder.IsValidMediaAssistRecord(frame))
            return false;

        parsed = new AacpParsedEvent.MediaAssistRecordReceived(
            Enrolled: frame[9] == 0x01,
            CallsEnabled: frame[AacpPacketBuilder.MediaAssistCallsOffset] == 0x01,
            MediaEnabled: frame[AacpPacketBuilder.MediaAssistMediaOffset] == 0x01,
            RawRecord: frame.ToArray());
        return true;
    }

    // ---- W20: AirPods Pro 3 Heart Rate (0x0017 RTBuddy protobuf, derived from WPods Aap.cs GPL-3.0) ----

    private const int MaxProtoLength = 16 * 1024;
    private const int MaxProtoFields = 96;
    private const int MaxProtoFieldNumber = 4096;
    private const int MaxProtoDepth = 3;

    public static bool TryParseHeartRate(ReadOnlySpan<byte> frame, out AacpParsedEvent? parsed)
    {
        parsed = null;
        if (frame.Length < 12 || frame[8] != 0x10 || frame[9] != 0x00)
            return false;

        int length = frame[10] | (frame[11] << 8);
        if (length <= 0 || length > frame.Length - 12)
            return false;

        ReadOnlySpan<byte> message = frame.Slice(12, length);
        if (!IsValidProtoMessage(message))
            return false;

        ulong logType = 0;
        int pos = 0;
        while (ReadProtoField(message, ref pos, out int number, out int wire, out ulong scalar, out _))
        {
            if (number == 2 && wire == 0)
            {
                logType = scalar;
                break;
            }
        }
        if (logType is not (1 or 3))
            return false;

        pos = 0;
        while (ReadProtoField(message, ref pos, out _, out int wire, out _, out ReadOnlySpan<byte> bytes))
        {
            if (wire == 2 && FindHeartRateCommand(bytes, 0, out byte bpm, out byte confidence))
            {
                parsed = new AacpParsedEvent.HeartRateReadingReceived(bpm, confidence, DateTimeOffset.UtcNow);
                return true;
            }
        }
        return false;
    }

    private static bool FindHeartRateCommand(ReadOnlySpan<byte> data, int depth, out byte bpm, out byte confidence)
    {
        bpm = 0;
        confidence = 0;
        if (depth > MaxProtoDepth || !IsValidProtoMessage(data))
            return false;

        int pos = 0;
        while (ReadProtoField(data, ref pos, out int number, out int wire, out ulong service, out _))
        {
            if (number == 1 && wire == 0)
            {
                if (service is 19 or 20 or 84)
                {
                    int inner = 0;
                    while (ReadProtoField(data, ref inner, out int n, out int w, out _, out ReadOnlySpan<byte> payload))
                    {
                        if (n == 3 && w == 2 && FindHeartRatePayload(payload, 0, out bpm, out confidence))
                            return true;
                    }
                }
                break;
            }
        }

        pos = 0;
        while (ReadProtoField(data, ref pos, out _, out int wire, out _, out ReadOnlySpan<byte> bytes))
        {
            if (wire == 2 && FindHeartRateCommand(bytes, depth + 1, out bpm, out confidence))
                return true;
        }
        return false;
    }

    private static bool FindHeartRatePayload(ReadOnlySpan<byte> data, int depth, out byte bpm, out byte confidence)
    {
        if (data.Length == 18 && IsHeartRateReading(data, out bpm, out confidence))
            return true;

        bpm = 0;
        confidence = 0;
        if (depth >= MaxProtoDepth || !IsValidProtoMessage(data))
            return false;

        int pos = 0;
        while (ReadProtoField(data, ref pos, out _, out int wire, out _, out ReadOnlySpan<byte> bytes))
        {
            if (wire == 2 && FindHeartRatePayload(bytes, depth + 1, out bpm, out confidence))
                return true;
        }
        return false;
    }

    private static bool IsHeartRateReading(ReadOnlySpan<byte> data, out byte bpm, out byte confidence)
    {
        bpm = data[1];
        confidence = data[2];
        if (bpm is < 30 or > 220 || confidence < 0x80)
            return false;

        byte a = data[15], b = data[16], c = data[17];
        return (a == 0x10 && b == 0x00 && c is 0x00 or 0x80)
            || (a == 0x20 && b == 0x00 && c == 0x00)
            || (a == 0x20 && b == 0x80 && c == 0x00)
            || (a == 0x20 && b == 0x02 && c == 0x80)
            || (a == 0x20 && b == 0x82 && c == 0x80);
    }

    private static bool IsValidProtoMessage(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxProtoLength)
            return false;
        int pos = 0, fields = 0;
        while (pos < data.Length)
        {
            if (fields++ >= MaxProtoFields || !ReadProtoField(data, ref pos, out _, out _, out _, out _))
                return false;
        }
        return true;
    }

    private static bool ReadProtoField(ReadOnlySpan<byte> data, ref int pos, out int number, out int wire, out ulong scalar, out ReadOnlySpan<byte> bytes)
    {
        number = 0;
        wire = 0;
        scalar = 0;
        bytes = default;
        if (pos >= data.Length || !ReadProtoVarint(data, ref pos, out ulong key))
            return false;

        number = (int)Math.Min(key >> 3, int.MaxValue);
        wire = (int)(key & 7);
        if (number is 0 or > MaxProtoFieldNumber)
            return false;

        switch (wire)
        {
            case 0:
                return ReadProtoVarint(data, ref pos, out scalar);
            case 2:
                if (!ReadProtoVarint(data, ref pos, out ulong length) || length > (ulong)(data.Length - pos))
                    return false;
                bytes = data.Slice(pos, (int)length);
                pos += (int)length;
                return true;
            case 1 or 5:
                int size = wire == 1 ? 8 : 4;
                if (data.Length - pos < size)
                    return false;
                bytes = data.Slice(pos, size);
                pos += size;
                return true;
            default:
                return false;
        }
    }

    private static bool ReadProtoVarint(ReadOnlySpan<byte> data, ref int pos, out ulong value)
    {
        value = 0;
        for (int shift = 0; pos < data.Length && shift < 64; shift += 7)
        {
            byte current = data[pos++];
            if (shift == 63 && current > 1)
                return false;
            value |= (ulong)(current & 0x7F) << shift;
            if ((current & 0x80) == 0)
                return true;
        }
        return false;
    }
}

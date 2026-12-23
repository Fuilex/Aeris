using Aeris.Core.Protocol;

namespace Aeris.Core.Models;

/// <summary>
/// Hardware 3-band equalizer mode stored directly in AirPods NVRAM (iOS 27 AACP opcode 0x63).
/// State 1 = Recommended (Apple default tuning), State 2 = Custom (user 3-band curve).
/// </summary>
public enum CustomEqMode : byte
{
    Recommended = 0x01,
    Custom = 0x02
}

public enum CustomEqBand
{
    Low = 0,
    Mid = 1,
    High = 2
}

public enum CustomEqSupportStatus
{
    UnsupportedModel,
    AapChannelRequired,
    FirmwareUnconfirmed,
    Supported,
    /// <summary>Model supports Custom EQ and firmware major >= 8, but device has not yet echoed 0x63.</summary>
    FirmwareHypothesis
}

/// <summary>
/// Represents the native 3-band hardware equalizer settings persisted on AirPods (AACP opcode 0x63).
/// Band range is 0–100 with 50 as the neutral flat position.
/// Protocol layout documented by LibrePods (GPL-3.0).
/// </summary>
public sealed record CustomEqSettings(CustomEqMode Mode, int Low, int Mid, int High)
{
    public const int MinBandValue = 0;
    public const int MaxBandValue = 100;
    public const int NeutralValue = 50;

    public static CustomEqSettings Default { get; } = new(CustomEqMode.Recommended, NeutralValue, NeutralValue, NeutralValue);

    public bool IsCustom => Mode == CustomEqMode.Custom;

    public bool IsNeutral => Low == NeutralValue && Mid == NeutralValue && High == NeutralValue;

    public CustomEqSettings Clamped() => new(
        Mode == CustomEqMode.Custom ? CustomEqMode.Custom : CustomEqMode.Recommended,
        Math.Clamp(Low, MinBandValue, MaxBandValue),
        Math.Clamp(Mid, MinBandValue, MaxBandValue),
        Math.Clamp(High, MinBandValue, MaxBandValue));

    public CustomEqSettings WithMode(CustomEqMode mode) => this with { Mode = mode };

    public CustomEqSettings WithBands(int low, int mid, int high) => new(
        Mode,
        Math.Clamp(low, MinBandValue, MaxBandValue),
        Math.Clamp(mid, MinBandValue, MaxBandValue),
        Math.Clamp(high, MinBandValue, MaxBandValue));

    public CustomEqSettings ResetBands() => this with
    {
        Low = NeutralValue,
        Mid = NeutralValue,
        High = NeutralValue
    };

    /// <summary>
    /// Builds the 9-byte AACP Custom EQ body (opcode + LE length + sub-id + state + low/mid/high),
    /// matching LibrePods CustomEq.toPacket().
    /// </summary>
    public byte[] ToPayload()
    {
        var c = Clamped();
        return
        [
            (byte)(AacpPacketBuilder.OpcodeCustomEq & 0xFF),
            (byte)((AacpPacketBuilder.OpcodeCustomEq >> 8) & 0xFF),
            0x05, 0x00, // payload length = 5 (LE)
            0x01,       // record identifier
            (byte)c.Mode,
            (byte)c.Low,
            (byte)c.Mid,
            (byte)c.High
        ];
    }

    /// <summary>
    /// Builds the complete 13-byte L2CAP PSM 0x1001 AACP frame (04 00 04 00 + body).
    /// </summary>
    public byte[] ToPacket()
    {
        var c = Clamped();
        return
        [
            0x04, 0x00, 0x04, 0x00,
            (byte)(AacpPacketBuilder.OpcodeCustomEq & 0xFF),
            (byte)((AacpPacketBuilder.OpcodeCustomEq >> 8) & 0xFF),
            0x05, 0x00, // payload length = 5 (LE)
            0x01,       // record identifier
            (byte)c.Mode,
            (byte)c.Low,
            (byte)c.Mid,
            (byte)c.High
        ];
    }
}

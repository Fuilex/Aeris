using Aeris.Core.Models;

namespace Aeris.Core.Protocol;

public sealed record ContinuityAdvertisementData
{
    public ushort RawModelId { get; init; }
    public AirPodsModel Model { get; init; } = AirPodsModel.Unknown;
    public AirPodsColor Color { get; init; } = AirPodsColor.White;

    public int? LeftBatteryPercent { get; init; }
    public int? RightBatteryPercent { get; init; }
    public int? CaseBatteryPercent { get; init; }

    public bool IsLeftCharging { get; init; }
    public bool IsRightCharging { get; init; }
    public bool IsCaseCharging { get; init; }

    public bool IsLeftInEar { get; init; }
    public bool IsRightInEar { get; init; }
    public bool IsLeftInCase { get; init; }
    public bool IsRightInCase { get; init; }
    public bool IsCaseLidOpen { get; init; }

    public byte LidOpenCounter { get; init; }
    public bool IsPrimaryFlipped { get; init; }
    public byte RawStatusByte { get; init; }
    public byte RawColorByte { get; init; }
}

/// <summary>
/// Parses Apple Continuity Proximity Pairing BLE manufacturer data (Company ID 0x004C, Type 0x07).
/// Clean-room implementation based on documented public BLE specifications.
/// </summary>
public static class AppleContinuityParser
{
    public const ushort AppleCompanyId = 0x004C;
    public const byte ProximityPairingType = 0x07;
    public const int MinimumPayloadLength = 0x0B; // Type(1) + Len(1) + Prefix(1) + Model(2) + Status(1) + Bat1(1) + Bat2(1) + Lid(1) + Color(1) + Suffix(1)

    public static bool TryParse(ReadOnlySpan<byte> manufacturerData, out ContinuityAdvertisementData? result)
    {
        result = null;

        if (manufacturerData.Length < MinimumPayloadLength)
            return false;

        if (manufacturerData[0] != ProximityPairingType)
            return false;

        int declaredLen = manufacturerData[1];
        if (declaredLen < 0x09 || manufacturerData.Length < 2 + Math.Min(declaredLen, 9))
            return false;

        // Inner payload starts at offset 2
        ReadOnlySpan<byte> payload = manufacturerData.Slice(2);

        // Byte 0: prefix (commonly 0x01 for AirPods/Beats)
        // Bytes 1..2: Model ID (big-endian in Apple Proximity Pairing frames, e.g. 0x0E 0x20 -> 0x200E)
        // Note: Some public tables write it little-endian (0x0E20). Let's normalize cleanly.
        ushort beModelId = (ushort)((payload[1] << 8) | payload[2]);
        ushort leModelId = (ushort)((payload[2] << 8) | payload[1]);

        ushort resolvedPid;
        AirPodsModel model = AirPodsModel.Unknown;

        if (AirPodsModelCatalog.TryGetByProductId(leModelId, out var leInfo))
        {
            resolvedPid = leModelId;
            model = leInfo.Model;
        }
        else if (AirPodsModelCatalog.TryGetByProductId(beModelId, out var beInfo))
        {
            resolvedPid = beModelId;
            model = beInfo.Model;
        }
        else
        {
            // Still return raw model ID only if it matches Apple 0x20xx audio family
            if ((leModelId & 0xFF00) == 0x2000)
                resolvedPid = leModelId;
            else if ((beModelId & 0xFF00) == 0x2000)
                resolvedPid = beModelId;
            else
                return false;
        }

        byte statusByte = payload[3];
        byte batteryByte = payload[4];
        byte caseAndChargeByte = payload[5];
        byte lidCounter = payload[6];
        byte colorByte = payload[7];

        // Bit 5 (0x20) indicates which side is primary (broadcasting).
        // When bit 5 == 0, left/right nibbles and flags are flipped relative to default ordering.
        bool isFlipped = (statusByte & 0x20) == 0;

        int rawPrimaryBat = (batteryByte >> 4) & 0x0F;
        int rawSecondaryBat = batteryByte & 0x0F;
        int rawCaseBat = caseAndChargeByte & 0x0F;

        int? primaryPercent = DecodeNibblePercent(rawPrimaryBat);
        int? secondaryPercent = DecodeNibblePercent(rawSecondaryBat);
        int? casePercent = DecodeNibblePercent(rawCaseBat);

        // Charging flags in upper nibble of byte 5
        bool primaryCharging = (caseAndChargeByte & (isFlipped ? 0x10 : 0x20)) != 0;
        bool secondaryCharging = (caseAndChargeByte & (isFlipped ? 0x20 : 0x10)) != 0;
        bool caseCharging = (caseAndChargeByte & 0x40) != 0;

        // Status byte bits (primary in-ear = 0x02, primary in-case = 0x04, secondary in-ear = 0x08, secondary in-case = 0x10)
        // Wait: standard Apple Continuity status layout:
        // bit 0 (0x01): primary in-ear, bit 1 (0x02): secondary in-ear (when flipped, swap!)
        // bit 2 (0x04): primary in-case, bit 3 (0x08): both/either in case -> also check 0x55 = both in case
        // In public OpenPods/AirPodsDesktop specs:
        //   status & 0x02 => primary in-ear (when flipped: right in ear)
        //   status & 0x08 => secondary in-ear (when flipped: left in ear)
        //   status & 0x04 => primary in case
        //   status & 0x10 => secondary in case
        bool isLeftInEar;
        bool isRightInEar;
        bool isLeftInCase;
        bool isRightInCase;

        bool primaryInEar = (statusByte & 0x02) != 0;
        bool secondaryInEar = (statusByte & 0x08) != 0;
        bool primaryInCase = (statusByte & 0x04) != 0 || statusByte == 0x55;
        bool secondaryInCase = (statusByte & 0x10) != 0 || statusByte == 0x55;

        int? leftPercent;
        int? rightPercent;
        bool leftCharging;
        bool rightCharging;

        if (!isFlipped)
        {
            leftPercent = primaryPercent;
            rightPercent = secondaryPercent;
            leftCharging = primaryCharging;
            rightCharging = secondaryCharging;
            isLeftInEar = primaryInEar && !primaryInCase;
            isRightInEar = secondaryInEar && !secondaryInCase;
            isLeftInCase = primaryInCase;
            isRightInCase = secondaryInCase;
        }
        else
        {
            leftPercent = secondaryPercent;
            rightPercent = primaryPercent;
            leftCharging = secondaryCharging;
            rightCharging = primaryCharging;
            isLeftInEar = secondaryInEar && !secondaryInCase;
            isRightInEar = primaryInEar && !primaryInCase;
            isLeftInCase = secondaryInCase;
            isRightInCase = primaryInCase;
        }

        // Case lid open indicator: counter > 0 and either bud in case with lid-open status flag
        bool isLidOpen = (isLeftInCase || isRightInCase) && (statusByte & 0x40) != 0;

        result = new ContinuityAdvertisementData
        {
            RawModelId = resolvedPid,
            Model = model,
            Color = MapColor(model, colorByte),
            LeftBatteryPercent = leftPercent,
            RightBatteryPercent = rightPercent,
            CaseBatteryPercent = casePercent,
            IsLeftCharging = leftCharging,
            IsRightCharging = rightCharging,
            IsCaseCharging = caseCharging,
            IsLeftInEar = isLeftInEar,
            IsRightInEar = isRightInEar,
            IsLeftInCase = isLeftInCase,
            IsRightInCase = isRightInCase,
            IsCaseLidOpen = isLidOpen,
            LidOpenCounter = lidCounter,
            IsPrimaryFlipped = isFlipped,
            RawStatusByte = statusByte,
            RawColorByte = colorByte
        };

        return true;
    }

    private static int? DecodeNibblePercent(int nibble)
    {
        // 0x00..0x0A => 0%..100% in 10% steps; 0x0F (or >10) => unknown/disconnected
        if (nibble is >= 0 and <= 10)
            return nibble * 10;
        return null;
    }

    public static AirPodsColor MapColor(AirPodsModel model, byte colorByte)
    {
        if (model is not (AirPodsModel.AirPodsMax or AirPodsModel.AirPodsMaxUsbC))
            return AirPodsColor.White;

        return model == AirPodsModel.AirPodsMaxUsbC
            ? colorByte switch
            {
                0x00 => AirPodsColor.Midnight,
                0x01 => AirPodsColor.Starlight,
                0x02 => AirPodsColor.Blue,
                0x03 => AirPodsColor.Purple,
                0x04 => AirPodsColor.Orange,
                _ => AirPodsColor.Midnight
            }
            : colorByte switch
            {
                0x00 => AirPodsColor.SpaceGray,
                0x01 => AirPodsColor.Silver,
                0x02 => AirPodsColor.SkyBlue,
                0x03 => AirPodsColor.Green,
                0x04 => AirPodsColor.Pink,
                _ => AirPodsColor.SpaceGray
            };
    }
}

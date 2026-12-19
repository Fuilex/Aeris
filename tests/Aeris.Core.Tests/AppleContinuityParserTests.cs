using Aeris.Core.Models;
using Aeris.Core.Protocol;
using Xunit;

namespace Aeris.Core.Tests;

public class AppleContinuityParserTests
{
    [Theory]
    [InlineData(0x02, 0x20, AirPodsModel.AirPods1)]
    [InlineData(0x0F, 0x20, AirPodsModel.AirPods2)]
    [InlineData(0x13, 0x20, AirPodsModel.AirPods3)]
    [InlineData(0x19, 0x20, AirPodsModel.AirPods4)]
    [InlineData(0x1B, 0x20, AirPodsModel.AirPods4Anc)]
    [InlineData(0x0E, 0x20, AirPodsModel.AirPodsPro1)]
    [InlineData(0x14, 0x20, AirPodsModel.AirPodsPro2)]
    [InlineData(0x24, 0x20, AirPodsModel.AirPodsPro2UsbC)]
    [InlineData(0x27, 0x20, AirPodsModel.AirPodsPro3)]
    [InlineData(0x0A, 0x20, AirPodsModel.AirPodsMax)]
    [InlineData(0x1F, 0x20, AirPodsModel.AirPodsMaxUsbC)]
    public void ParsesAllSupportedAirPodsModels(byte modelLo, byte modelHi, AirPodsModel expected)
    {
        byte[] packet =
        [
            0x07, 0x19, 0x01, modelLo, modelHi,
            0x20, // not flipped
            0x89, // primary=8 (80%), secondary=9 (90%)
            0x45, // case=5 (50%), case charging flag 0x40
            0x02, // lid counter
            0x00, // color
            0x00  // suffix
        ];

        Assert.True(AppleContinuityParser.TryParse(packet, out var data));
        Assert.NotNull(data);
        Assert.Equal(expected, data!.Model);
        Assert.Equal(80, data.LeftBatteryPercent);
        Assert.Equal(90, data.RightBatteryPercent);
        Assert.Equal(50, data.CaseBatteryPercent);
        Assert.True(data.IsCaseCharging);
        Assert.False(data.IsPrimaryFlipped);
    }

    [Fact]
    public void RespectsFlippedPrimaryPodBit()
    {
        // Bit 5 (0x20) == 0 -> flipped
        byte[] packet =
        [
            0x07, 0x19, 0x01, 0x24, 0x20, // AirPods Pro 2 USB-C
            0x00, // flipped!
            0x94, // primary (Right) = 90%, secondary (Left) = 40%
            0x1F, // case = 0x0F (unavailable!), secondary (Left) charging
            0x01, 0x00, 0x00
        ];

        Assert.True(AppleContinuityParser.TryParse(packet, out var data));
        Assert.NotNull(data);
        Assert.True(data!.IsPrimaryFlipped);
        Assert.Equal(40, data.LeftBatteryPercent);
        Assert.Equal(90, data.RightBatteryPercent);
        Assert.Null(data.CaseBatteryPercent);
        Assert.True(data.IsRightCharging);
    }

    [Fact]
    public void MapsAirPodsMaxUsbCColorCodes()
    {
        Assert.Equal(AirPodsColor.Midnight, AppleContinuityParser.MapColor(AirPodsModel.AirPodsMaxUsbC, 0x00));
        Assert.Equal(AirPodsColor.Starlight, AppleContinuityParser.MapColor(AirPodsModel.AirPodsMaxUsbC, 0x01));
        Assert.Equal(AirPodsColor.Blue, AppleContinuityParser.MapColor(AirPodsModel.AirPodsMaxUsbC, 0x02));
        Assert.Equal(AirPodsColor.Purple, AppleContinuityParser.MapColor(AirPodsModel.AirPodsMaxUsbC, 0x03));
        Assert.Equal(AirPodsColor.Orange, AppleContinuityParser.MapColor(AirPodsModel.AirPodsMaxUsbC, 0x04));
        Assert.Equal(AirPodsColor.SkyBlue, AppleContinuityParser.MapColor(AirPodsModel.AirPodsMax, 0x02));
    }

    [Fact]
    public void RejectsShortOrNonProximityPackets()
    {
        Assert.False(AppleContinuityParser.TryParse([0x07, 0x19, 0x01], out _));
        Assert.False(AppleContinuityParser.TryParse([0x10, 0x05, 0x01, 0x24, 0x20, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00], out _));
    }
}

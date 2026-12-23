using Aeris.Core.Models;
using Aeris.Core.Protocol;
using Xunit;

namespace Aeris.Core.Tests;

public class AacpProtocolTests
{
    [Fact]
    public void BuildsExactHandshakeAndNotificationPackets()
    {
        byte[] expectedHandshake =
        [
            0x00, 0x00, 0x04, 0x00, 0x01, 0x00, 0x02, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
        ];
        Assert.Equal(expectedHandshake, AacpPacketBuilder.BuildHandshake());

        byte[] expectedNotify = [0x04, 0x00, 0x04, 0x00, 0x0F, 0x00, 0xFF, 0xFF, 0xFF, 0xFF];
        Assert.Equal(expectedNotify, AacpPacketBuilder.BuildRequestNotifications());
    }

    [Theory]
    [InlineData(ListeningMode.Off, 0x01)]
    [InlineData(ListeningMode.NoiseCancellation, 0x02)]
    [InlineData(ListeningMode.Transparency, 0x03)]
    [InlineData(ListeningMode.Adaptive, 0x04)]
    public void BuildsExactListeningModeControlCommands(ListeningMode mode, byte expectedByte)
    {
        byte[] expected = [0x04, 0x00, 0x04, 0x00, 0x09, 0x00, 0x0D, expectedByte, 0x00, 0x00, 0x00];
        Assert.Equal(expected, AacpPacketBuilder.BuildSetListeningMode(mode));
    }

    [Fact]
    public void BuildsAllowOffConversationAndPersonalizedVolumeCommands()
    {
        Assert.Equal(new byte[] { 0x04, 0x00, 0x04, 0x00, 0x09, 0x00, 0x34, 0x01, 0x00, 0x00, 0x00 },
            AacpPacketBuilder.BuildSetAllowOffOption(true));
        Assert.Equal(new byte[] { 0x04, 0x00, 0x04, 0x00, 0x09, 0x00, 0x28, 0x01, 0x00, 0x00, 0x00 },
            AacpPacketBuilder.BuildSetConversationAwareness(true));
        Assert.Equal(new byte[] { 0x04, 0x00, 0x04, 0x00, 0x09, 0x00, 0x26, 0x02, 0x00, 0x00, 0x00 },
            AacpPacketBuilder.BuildSetPersonalizedVolume(false));
    }

    [Fact]
    public void ParsesIncomingBatteryEarDetectionAndListeningMode()
    {
        byte[] batPacket =
        [
            0x04, 0x00, 0x04, 0x00, 0x04, 0x00,
            0x03, // count
            0x04, 0x01, 84, 0x02, 0x01, // Left 84% discharging
            0x02, 0x01, 91, 0x01, 0x01, // Right 91% charging
            0x08, 0x01, 64, 0x02, 0x01  // Case 64% discharging
        ];
        Assert.True(AacpPacketParser.TryParse(batPacket, out var batEv));
        var bat = Assert.IsType<AacpParsedEvent.BatteryReport>(batEv);
        Assert.Equal(3, bat.Entries.Count);
        Assert.Equal(84, bat.Entries[0].Percent);
        Assert.Equal(91, bat.Entries[1].Percent);
        Assert.Equal(64, bat.Entries[2].Percent);

        byte[] earPacket = [0x04, 0x00, 0x04, 0x00, 0x06, 0x00, 0x00, 0x02];
        Assert.True(AacpPacketParser.TryParse(earPacket, out var earEv));
        var ear = Assert.IsType<AacpParsedEvent.EarDetectionReport>(earEv);
        Assert.Equal(EarDetectionState.InEar, ear.Primary);
        Assert.Equal(EarDetectionState.InCase, ear.Secondary);

        byte[] modePacket = [0x04, 0x00, 0x04, 0x00, 0x09, 0x00, 0x0D, 0x04, 0x00, 0x00, 0x00];
        Assert.True(AacpPacketParser.TryParse(modePacket, out var modeEv));
        var mode = Assert.IsType<AacpParsedEvent.ListeningModeChanged>(modeEv);
        Assert.Equal(ListeningMode.Adaptive, mode.Mode);
    }

    [Fact]
    public void BuildsFeatureFlagsAndEarDetectionNotificationVariants()
    {
        byte[] expectedFlags = [0x04, 0x00, 0x04, 0x00, 0x4D, 0x00, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.Equal(expectedFlags, AacpPacketBuilder.BuildFeatureFlags());

        byte[] expectedEarOff = [0x04, 0x00, 0x04, 0x00, 0x0F, 0x00, 0xFF, 0xFF, 0xFD, 0xFF];
        Assert.Equal(expectedEarOff, AacpPacketBuilder.BuildRequestNotifications(earDetectionEnabled: false));
    }

    [Fact]
    public void ParsesBudRoleTransitionalEarAltChargingAndAppleModelMetadata()
    {
        // Bud role 0x08: 0x02 => right bud is primary
        byte[] budRole = [0x04, 0x00, 0x04, 0x00, 0x08, 0x00, 0x02];
        Assert.True(AacpPacketParser.TryParse(budRole, out var roleEv));
        var role = Assert.IsType<AacpParsedEvent.BudRoleChanged>(roleEv);
        Assert.False(role.LeftIsPrimary);

        // Ear detection 0x04 = transitional bud-in-motion
        byte[] earMotion = [0x04, 0x00, 0x04, 0x00, 0x06, 0x00, 0x04, 0x00];
        Assert.True(AacpPacketParser.TryParse(earMotion, out var earEv));
        var ear = Assert.IsType<AacpParsedEvent.EarDetectionReport>(earEv);
        Assert.True(ear.PrimaryTransitional);
        Assert.False(ear.SecondaryTransitional);
        Assert.Equal(EarDetectionState.InEar, ear.Secondary);

        // Battery alt charging code 0x05 + absent component 0xFF
        byte[] batAlt =
        [
            0x04, 0x00, 0x04, 0x00, 0x04, 0x00,
            0x02,
            0x04, 0x01, 77, 0x05, 0x01,
            0x08, 0x01, 0xFF, 0x02, 0x01
        ];
        Assert.True(AacpPacketParser.TryParse(batAlt, out var batEv));
        var bat = Assert.IsType<AacpParsedEvent.BatteryReport>(batEv);
        Assert.Equal(2, bat.Entries.Count);
        Assert.Equal(77, bat.Entries[0].Percent);
        Assert.True(AacpPacketParser.IsChargingStatus(bat.Entries[0].ChargingState));
        Assert.Equal(-1, bat.Entries[1].Percent);

        // 0x1D metadata with 5-byte header + UTF-8 device name + Apple model number A3047
        byte[] metaHeader = [0x04, 0x00, 0x04, 0x00, 0x1D, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00];
        byte[] metaStrings = System.Text.Encoding.UTF8.GetBytes("AirPods Pro (Danila)\0A3047\0Apple Inc.\0H1234567890A\07B21\0");
        byte[] metaPacket = [.. metaHeader, .. metaStrings];
        Assert.True(AacpPacketParser.TryParse(metaPacket, out var metaEv));
        var meta = Assert.IsType<AacpParsedEvent.MetadataReceived>(metaEv);
        Assert.Equal("A3047", meta.ModelName);
        Assert.Equal("AirPods Pro (Danila)", meta.DeviceName);
        Assert.Equal("7B21", meta.FirmwareVersion);
        Assert.True(AirPodsModelCatalog.TryGetByAppleModelNumber(meta.ModelName, out var modelInfo));
        Assert.Equal(AirPodsModel.AirPodsPro2UsbC, modelInfo.Model);
    }

    [Fact]
    public void BuildsExactEqFeatureEnableAndCustomEqPackets()
    {
        // Opcode 0x29 raw enable packet: 04 00 04 00 | 29 00 | 00 FF*7
        byte[] expectedEnable =
        [
            0x04, 0x00, 0x04, 0x00,
            0x29, 0x00,
            0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF
        ];
        Assert.Equal(expectedEnable, AacpPacketBuilder.BuildEqFeatureEnable());

        // Custom EQ enabled (state=2), Low=72, Mid=48, High=65
        var custom = new CustomEqSettings(CustomEqMode.Custom, 72, 48, 65);
        byte[] expectedCustom =
        [
            0x04, 0x00, 0x04, 0x00,
            0x63, 0x00,
            0x05, 0x00,
            0x01, 0x02, 72, 48, 65
        ];
        Assert.Equal(expectedCustom, custom.ToPacket());
        Assert.Equal(expectedCustom, AacpPacketBuilder.BuildSetCustomEq(custom));
        Assert.Equal(expectedCustom[4..], custom.ToPayload());

        // Recommended mode (state=1) + boundary clamping
        byte[] expectedRecommended =
        [
            0x04, 0x00, 0x04, 0x00,
            0x63, 0x00,
            0x05, 0x00,
            0x01, 0x01, 0, 50, 100
        ];
        Assert.Equal(expectedRecommended, AacpPacketBuilder.BuildSetCustomEq(false, -10, 50, 145));
    }

    [Fact]
    public void ParsesInboundCustomEqPacketsAndRejectsInvalidFrames()
    {
        byte[] validCustom = [0x04, 0x00, 0x04, 0x00, 0x63, 0x00, 0x05, 0x00, 0x01, 0x02, 82, 44, 61];
        Assert.True(AacpPacketParser.TryParse(validCustom, out var ev));
        var parsed = Assert.IsType<AacpParsedEvent.CustomEqReceived>(ev);
        Assert.Equal(CustomEqMode.Custom, parsed.Settings.Mode);
        Assert.True(parsed.Settings.IsCustom);
        Assert.Equal(82, parsed.Settings.Low);
        Assert.Equal(44, parsed.Settings.Mid);
        Assert.Equal(61, parsed.Settings.High);

        byte[] validRecommended = [0x04, 0x00, 0x04, 0x00, 0x63, 0x00, 0x05, 0x00, 0x01, 0x01, 50, 50, 50];
        Assert.True(AacpPacketParser.TryParse(validRecommended, out var recEv));
        var rec = Assert.IsType<AacpParsedEvent.CustomEqReceived>(recEv);
        Assert.Equal(CustomEqMode.Recommended, rec.Settings.Mode);
        Assert.False(rec.Settings.IsCustom);
        Assert.True(rec.Settings.IsNeutral);

        // Truncated or invalid state must fail cleanly
        byte[] truncated = [0x04, 0x00, 0x04, 0x00, 0x63, 0x00, 0x05, 0x00, 0x01];
        Assert.False(AacpPacketParser.TryParse(truncated, out _));

        byte[] invalidState = [0x04, 0x00, 0x04, 0x00, 0x63, 0x00, 0x05, 0x00, 0x01, 0x09, 50, 50, 50];
        Assert.False(AacpPacketParser.TryParse(invalidState, out _));
    }

    [Fact]
    public void EvaluatesCustomEqSupportByModelFirmwareAndHardwareConfirmation()
    {
        Assert.Equal(
            CustomEqSupportStatus.UnsupportedModel,
            Aeris.Core.Services.DeviceCapabilitiesService.EvaluateCustomEqSupport(AirPodsModel.AirPodsPro1, "6F21", false, true));

        Assert.Equal(
            CustomEqSupportStatus.AapChannelRequired,
            Aeris.Core.Services.DeviceCapabilitiesService.EvaluateCustomEqSupport(AirPodsModel.AirPodsPro2UsbC, "8A21", false, false));

        Assert.Equal(
            CustomEqSupportStatus.Supported,
            Aeris.Core.Services.DeviceCapabilitiesService.EvaluateCustomEqSupport(AirPodsModel.AirPodsPro2UsbC, "7B21", hasReceivedHardwareEq: true, isAapConnected: true));

        Assert.Equal(
            CustomEqSupportStatus.FirmwareHypothesis,
            Aeris.Core.Services.DeviceCapabilitiesService.EvaluateCustomEqSupport(AirPodsModel.AirPodsPro3, "8A14", hasReceivedHardwareEq: false, isAapConnected: true));

        Assert.Equal(
            CustomEqSupportStatus.FirmwareUnconfirmed,
            Aeris.Core.Services.DeviceCapabilitiesService.EvaluateCustomEqSupport(AirPodsModel.AirPodsPro2UsbC, "7B21", hasReceivedHardwareEq: false, isAapConnected: true));
    }
}

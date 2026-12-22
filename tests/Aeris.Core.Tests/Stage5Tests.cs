using System.Security.Cryptography;
using System.Text;
using Aeris.Core.Models;
using Aeris.Core.Protocol;
using Aeris.Core.Services;
using Xunit;

namespace Aeris.Core.Tests;

public sealed class Stage5Tests
{
    [Fact]
    public void W18_ModelCatalog_ResolvesAirPods5AndMax2AndPreservesLegacyEnumValues()
    {
        // Legacy enum integer values must stay backwards-compatible
        Assert.Equal(1, (int)AirPodsModel.AirPods1);
        Assert.Equal(8, (int)AirPodsModel.AirPodsPro2UsbC);
        Assert.Equal(11, (int)AirPodsModel.AirPodsMaxUsbC);

        Assert.True(AirPodsModelCatalog.TryGetByProductId(0x2030, out var ap5a));
        Assert.True(AirPodsModelCatalog.TryGetByProductId(0x2036, out var ap5b));
        Assert.Equal(AirPodsModel.AirPods5, ap5a.Model);
        Assert.Equal(AirPodsModel.AirPods5, ap5b.Model);

        Assert.True(AirPodsModelCatalog.TryGetByAppleModelNumber("A3531", out var ap5num));
        Assert.Equal(AirPodsModel.AirPods5, ap5num.Model);

        Assert.True(AirPodsModelCatalog.TryGetByAppleModelNumber("A3454", out var max2));
        Assert.Equal(AirPodsModel.AirPodsMax2, max2.Model);
        Assert.True(DeviceCapabilitiesService.GetCapabilities(AirPodsModel.AirPodsMax2).SupportsAdaptive);
        Assert.True(DeviceCapabilitiesService.GetCapabilities(AirPodsModel.AirPodsMax2).IsOverEarSingleBattery);
    }

    [Fact]
    public void W18_ManualArtworkOverride_NeverEnablesHardwareCommands()
    {
        // Physical device is AirPods 2 (no ANC, no EQ); user manually sets visual artwork to AirPods Pro 3
        var overrides = new Dictionary<string, DeviceVisualOverride>
        {
            ["AA:BB:CC:DD:EE:FF"] = new() { Model = AirPodsModel.AirPodsPro3 }
        };

        var (displayModel, isOverride) = AirPodsModelResolver.Resolve("AA:BB:CC:DD:EE:FF", 0x004C, 0x200F, null, "AirPods", overrides);
        var hardwareModel = AirPodsModelResolver.ResolveHardwareOnly(0x004C, 0x200F, null, "AirPods");

        Assert.True(isOverride);
        Assert.Equal(AirPodsModel.AirPodsPro3, displayModel);
        Assert.Equal(AirPodsModel.AirPods2, hardwareModel);

        var hwCaps = DeviceCapabilitiesService.ResolveHardwareCapabilities(hardwareModel, displayModel);
        Assert.False(hwCaps.SupportsNoiseCancellation);
        Assert.False(hwCaps.SupportsCustomEq);
        Assert.False(hwCaps.SupportsHeartRate);
    }

    [Fact]
    public void W18_CustomEqSupport_SeparatesConfirmed0x63FromFirmwareHypothesis()
    {
        var hypothesis = DeviceCapabilitiesService.EvaluateCustomEqSupport(
            AirPodsModel.AirPodsPro2UsbC, "8B25", hasReceivedHardwareEq: false, isAapConnected: true);
        var confirmed = DeviceCapabilitiesService.EvaluateCustomEqSupport(
            AirPodsModel.AirPodsPro2UsbC, "8B25", hasReceivedHardwareEq: true, isAapConnected: true);
        var unconfirmed = DeviceCapabilitiesService.EvaluateCustomEqSupport(
            AirPodsModel.AirPodsPro2UsbC, "7E93", hasReceivedHardwareEq: false, isAapConnected: true);

        Assert.Equal(CustomEqSupportStatus.FirmwareHypothesis, hypothesis);
        Assert.Equal(CustomEqSupportStatus.Supported, confirmed);
        Assert.Equal(CustomEqSupportStatus.FirmwareUnconfirmed, unconfirmed);
    }

    [Fact]
    public void W19_HearingAidAndMediaAssist_ParseAndPreserveAudiogramBytesExactly()
    {
        byte[] haFrame = AacpPacketBuilder.BuildSetHearingAid(true);
        Assert.True(AacpPacketParser.TryParse(haFrame, out var haEvt));
        var ha = Assert.IsType<AacpParsedEvent.HearingAidChanged>(haEvt);
        Assert.True(ha.Enrolled);
        Assert.True(ha.Enabled);

        // Synthetic 140-byte enrolled PME record with unique curve payload bytes
        byte[] pme = new byte[AacpPacketBuilder.MediaAssistRecordLength];
        pme[0] = 0x04; pme[2] = 0x04; pme[4] = 0x53; pme[5] = 0x00;
        pme[6] = 0x84; pme[7] = 0x00; pme[8] = 0x02;
        pme[9] = 0x01; // enrolled
        pme[10] = 0x02; // calls off
        pme[11] = 0x01; // media on
        for (int i = 12; i < pme.Length; i++) pme[i] = (byte)(i * 3);

        Assert.True(AacpPacketParser.TryParse(pme, out var maEvt));
        var ma = Assert.IsType<AacpParsedEvent.MediaAssistRecordReceived>(maEvt);
        Assert.True(ma.Enrolled);
        Assert.False(ma.CallsEnabled);
        Assert.True(ma.MediaEnabled);

        byte[] updated = AacpPacketBuilder.BuildSetMediaAssist(ma.RawRecord, callsEnabled: true, mediaEnabled: false);
        Assert.Equal(0x01, updated[10]);
        Assert.Equal(0x02, updated[11]);
        // Every audiogram curve byte (12..139) must remain bit-for-bit identical!
        for (int i = 12; i < pme.Length; i++)
            Assert.Equal(pme[i], updated[i]);

        // Unenrolled record MUST refuse write
        pme[9] = 0x02;
        Assert.Throws<InvalidOperationException>(() => AacpPacketBuilder.BuildSetMediaAssist(pme, true, true));
    }

    [Fact]
    public void W20_HeartRateRtBuddyProtobuf_ParsesValidReadingAndRejectsMalformed()
    {
        // Build minimal valid RTBuddy 0x17 protobuf payload:
        // Outer message: field 2 (logType=1), field 8 (length-delimited command)
        // Command: field 1 (service=84), field 3 (length-delimited 18-byte reading)
        byte[] reading = new byte[18];
        reading[1] = 74;   // 74 BPM
        reading[2] = 0xE0; // high confidence (>= 0x80)
        reading[15] = 0x10; reading[16] = 0x00; reading[17] = 0x80;

        byte[] cmd = new byte[2 + 2 + 18];
        cmd[0] = 0x08; cmd[1] = 84;   // field 1 varint = 84
        cmd[2] = 0x1A; cmd[3] = 18;   // field 3 bytes len 18
        Buffer.BlockCopy(reading, 0, cmd, 4, 18);

        byte[] proto = new byte[2 + 2 + cmd.Length];
        proto[0] = 0x10; proto[1] = 0x01; // field 2 varint logType = 1
        proto[2] = 0x42; proto[3] = (byte)cmd.Length; // field 8 bytes
        Buffer.BlockCopy(cmd, 0, proto, 4, cmd.Length);

        byte[] frame = new byte[12 + proto.Length];
        frame[0] = 0x04; frame[2] = 0x04; frame[4] = 0x17; frame[5] = 0x00;
        frame[8] = 0x10; frame[9] = 0x00;
        frame[10] = (byte)(proto.Length & 0xFF);
        frame[11] = (byte)(proto.Length >> 8);
        Buffer.BlockCopy(proto, 0, frame, 12, proto.Length);

        Assert.True(AacpPacketParser.TryParse(frame, out var evt));
        var hr = Assert.IsType<AacpParsedEvent.HeartRateReadingReceived>(evt);
        Assert.Equal((byte)74, hr.Bpm);
        Assert.Equal((byte)0xE0, hr.Confidence);

        // Out-of-range BPM (250) must be rejected
        frame[12 + 4 + 4 + 1] = 250;
        Assert.False(AacpPacketParser.TryParse(frame, out _));
    }

    [Fact]
    public void W21_UpdateVerificationService_HandlesChannelsSha256AndCallDeferral()
    {
        byte[] samplePayload = Encoding.UTF8.GetBytes("aeris-setup-binary-test");
        string shaHex = Convert.ToHexString(SHA256.HashData(samplePayload));

        string releasesJson = $$"""
        [
          {
            "tag_name": "v3.1.0-beta.1",
            "prerelease": true,
            "draft": false,
            "html_url": "https://github.com/Fuilex/Aeris/releases/tag/v3.1.0-beta.1",
            "body": "Beta build\n`{{shaHex}}  Aeris-Setup.exe`",
            "assets": [{ "name": "Aeris-Setup.exe", "browser_download_url": "https://example/beta.exe" }]
          },
          {
            "tag_name": "v3.0.5",
            "prerelease": false,
            "draft": false,
            "html_url": "https://github.com/Fuilex/Aeris/releases/tag/v3.0.5",
            "body": "Stable fixes\nAeris-Setup.exe: {{shaHex}}",
            "assets": [{ "name": "Aeris-Setup.exe", "browser_download_url": "https://example/stable.exe" }]
          }
        ]
        """;

        var stable = UpdateVerificationService.ParseGitHubReleaseJson(releasesJson, "3.0.0", UpdateChannel.Stable, 3);
        Assert.True(stable.UpdateAvailable);
        Assert.Equal("3.0.5", stable.LatestVersion);
        Assert.False(stable.IsPrerelease);
        Assert.Equal(shaHex, stable.InstallerAsset?.ExpectedSha256Hex);

        var beta = UpdateVerificationService.ParseGitHubReleaseJson(releasesJson, "3.0.0", UpdateChannel.Beta, 3);
        Assert.True(beta.UpdateAvailable);
        Assert.Equal("3.1.0", beta.LatestVersion);
        Assert.True(beta.IsPrerelease);

        Assert.True(UpdateVerificationService.VerifySha256(samplePayload, shaHex));
        Assert.False(UpdateVerificationService.VerifySha256(samplePayload, new string('0', 64)));

        var duringCall = UpdateVerificationService.EvaluateInstallReadiness(isCallActive: true, hasExpectedDigest: true, checksumVerified: true);
        Assert.False(duringCall.CanInstallNow);
        Assert.True(duringCall.DeferredByActiveCall);

        var badChecksum = UpdateVerificationService.EvaluateInstallReadiness(isCallActive: false, hasExpectedDigest: true, checksumVerified: false);
        Assert.False(badChecksum.CanInstallNow);
    }

    [Fact]
    public void W22_LocalizationCatalog_ValidatesAllFourShippedLocalePacks()
    {
        string localesDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Aeris.App", "locales"));
        var catalog = new LocalizationCatalog();
        int loaded = catalog.LoadFromDirectory(localesDir);

        Assert.True(loaded >= 4, $"Expected at least 4 locale packs (en, ru, uk, de), got {loaded}");
        foreach (string lang in new[] { "ru", "uk", "de" })
        {
            var report = catalog.ValidatePack("en", lang);
            Assert.True(report.IsValid, $"Locale '{lang}' invalid: missing=[{string.Join(',', report.MissingKeys)}], placeholders=[{string.Join(',', report.PlaceholderMismatches)}]");
        }
    }
}

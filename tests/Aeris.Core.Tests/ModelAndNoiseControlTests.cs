using Aeris.Core.Models;
using Aeris.Core.Services;
using Xunit;

namespace Aeris.Core.Tests;

public class ModelAndNoiseControlTests
{
    [Fact]
    public void ResolverIgnoresRenamedDeviceWhenHardwarePidPresent()
    {
        var (model, isOverride) = AirPodsModelResolver.Resolve(
            "981CA2DE957C",
            0x004C,
            0x2024,
            null,
            "My Custom Headphones");

        Assert.Equal(AirPodsModel.AirPodsPro2UsbC, model);
        Assert.False(isOverride);
    }

    [Fact]
    public void ResolverHonorsManualOverrideFirst()
    {
        var overrides = new Dictionary<string, DeviceVisualOverride>
        {
            ["981CA2DE957C"] = new() { Model = AirPodsModel.AirPodsPro3 }
        };

        var (model, isOverride) = AirPodsModelResolver.Resolve(
            "981CA2DE957C", 0x004C, 0x2024, null, "AirPods Pro", overrides);

        Assert.Equal(AirPodsModel.AirPodsPro3, model);
        Assert.True(isOverride);
    }

    [Theory]
    [InlineData(AirPodsModel.AirPods1)]
    [InlineData(AirPodsModel.AirPods2)]
    [InlineData(AirPodsModel.AirPods3)]
    [InlineData(AirPodsModel.AirPods4)]
    public void NonAncModelsNeverExposeNoiseControlModes(AirPodsModel model)
    {
        var caps = DeviceCapabilitiesService.GetCapabilities(model);
        Assert.False(caps.SupportsNoiseCancellation);
        Assert.Empty(caps.GetAvailableModes(includeOffMode: true));
    }

    [Fact]
    public void AncModelsReturnExactSupportedModes()
    {
        var pro2 = DeviceCapabilitiesService.GetCapabilities(AirPodsModel.AirPodsPro2UsbC);
        Assert.Equal(4, pro2.GetAvailableModes(includeOffMode: true).Count);
        Assert.Equal(3, pro2.GetAvailableModes(includeOffMode: false).Count);

        var max = DeviceCapabilitiesService.GetCapabilities(AirPodsModel.AirPodsMaxUsbC);
        Assert.True(max.IsOverEarSingleBattery);
        Assert.False(max.SupportsAdaptive);
        Assert.Equal(3, max.GetAvailableModes(includeOffMode: true).Count);
    }

    private sealed class FakeTransport : IListeningModeTransport
    {
        public bool IsConnected { get; set; } = true;
        public bool ReturnSentSuccess { get; set; } = true;
        public int SendCount { get; private set; }
        public ListeningMode? LastSent { get; private set; }

        public Task<bool> SendListeningModeAsync(ListeningMode mode, CancellationToken cancellationToken)
        {
            SendCount++;
            LastSent = mode;
            return Task.FromResult(ReturnSentSuccess);
        }
    }

    [Fact]
    public async Task CoordinatorOptimisticUpdateAndConfirmation()
    {
        var coord = new NoiseControlCoordinator(TimeSpan.FromMilliseconds(500));
        var transport = new FakeTransport();
        coord.AttachTransport(transport);
        coord.ApplyDeviceConfirmation(ListeningMode.Transparency);

        var task = coord.RequestModeAsync(ListeningMode.NoiseCancellation);
        Assert.Equal(ListeningMode.NoiseCancellation, coord.EffectiveMode);
        Assert.Equal(ListeningMode.Transparency, coord.ConfirmedMode);

        coord.ApplyDeviceConfirmation(ListeningMode.NoiseCancellation);
        var result = await task;

        Assert.Equal(NoiseControlTransitionResult.Confirmed, result);
        Assert.Equal(ListeningMode.NoiseCancellation, coord.ConfirmedMode);
        Assert.Null(coord.PendingMode);
    }

    [Fact]
    public async Task CoordinatorRollsBackOnTimeout()
    {
        var coord = new NoiseControlCoordinator(TimeSpan.FromMilliseconds(120));
        var transport = new FakeTransport();
        coord.AttachTransport(transport);
        coord.ApplyDeviceConfirmation(ListeningMode.Transparency);

        var result = await coord.RequestModeAsync(ListeningMode.Adaptive);

        Assert.Equal(NoiseControlTransitionResult.TimedOut, result);
        Assert.Equal(ListeningMode.Transparency, coord.EffectiveMode);
        Assert.Null(coord.PendingMode);
    }

    [Fact]
    public async Task CoordinatorHandlesTenRapidClicksCleanly()
    {
        var coord = new NoiseControlCoordinator(TimeSpan.FromMilliseconds(400));
        var transport = new FakeTransport();
        coord.AttachTransport(transport);
        coord.ApplyDeviceConfirmation(ListeningMode.Off);

        var modes = new[]
        {
            ListeningMode.Transparency, ListeningMode.Adaptive, ListeningMode.NoiseCancellation,
            ListeningMode.Off, ListeningMode.Transparency, ListeningMode.NoiseCancellation,
            ListeningMode.Adaptive, ListeningMode.Transparency, ListeningMode.Off,
            ListeningMode.NoiseCancellation
        };

        var tasks = modes.Select(m => coord.RequestModeAsync(m)).ToList();
        await Task.Delay(30);
        coord.ApplyDeviceConfirmation(ListeningMode.NoiseCancellation);
        await Task.WhenAll(tasks);

        Assert.Equal(ListeningMode.NoiseCancellation, coord.ConfirmedMode);
        Assert.Null(coord.PendingMode);
    }

    [Fact]
    public void BatteryAggregatorCachesLastKnownCaseAndPreventsAlertSpam()
    {
        var agg = new BatteryAggregator();
        var t0 = DateTimeOffset.UtcNow;

        agg.ApplyBleContinuityReading(80, 90, 60, false, false, false, false, t0);
        Assert.Equal(60, agg.Current.EffectiveCasePercent);

        // Next packet loses case reading (lid closed) -> keeps LastKnownCasePercent!
        agg.ApplyBleContinuityReading(15, 20, null, false, false, false, false, t0.AddSeconds(5));
        Assert.Null(agg.Current.CasePercent);
        Assert.Equal(60, agg.Current.LastKnownCasePercent);

        // Low battery alert fires once per discharge cycle
        Assert.True(agg.ShouldFireLowBatteryAlert(20, false));
        Assert.False(agg.ShouldFireLowBatteryAlert(20, false));
    }

    [Fact]
    public void LiveAacpOnePercentBatteryIsNeverDowngradedByCoarseBleOrHfp()
    {
        var agg = new BatteryAggregator();
        var t0 = DateTimeOffset.UtcNow;

        // Receive authoritative 1% AACP battery reading (39% / 41%)
        var aacp = agg.ApplyAacpReading(39, 41, null, null, false, false, false, false, t0);
        Assert.Equal(39, aacp.LeftPercent);
        Assert.Equal(41, aacp.RightPercent);
        Assert.Equal(1, aacp.PrecisionStep);
        Assert.Equal(BatteryDataSource.Aacp, aacp.Source);

        // 5 minutes later, BLE Continuity reports coarse 20%/40% nibbles while AAP channel is still live
        var afterBle = agg.ApplyBleContinuityReading(20, 40, 80, false, false, false, isOverEar: false, t0.AddMinutes(5), isAacpChannelLive: true);
        Assert.Equal(39, afterBle.LeftPercent);
        Assert.Equal(41, afterBle.RightPercent);
        Assert.Equal(80, afterBle.LastKnownCasePercent);
        Assert.Equal(BatteryDataSource.Aacp, afterBle.Source);
        Assert.Equal(1, afterBle.PrecisionStep);

        // Windows HFP fallback reports coarse 20% while AAP channel is live -> must NOT downgrade
        var afterHfp = agg.ApplyWindowsHfpFallback(20, isOverEar: false, t0.AddMinutes(6), isAacpChannelLive: true);
        Assert.Equal(39, afterHfp.LeftPercent);
        Assert.Equal(41, afterHfp.RightPercent);
        Assert.Equal(BatteryDataSource.Aacp, afterHfp.Source);
    }

    [Fact]
    public void NewHardwareAacpCommandsBuildAndParseCleanly()
    {
        byte[] ancStr = Aeris.Core.Protocol.AacpPacketBuilder.BuildSetAdaptiveNoiseStrength(73);
        Assert.True(Aeris.Core.Protocol.AacpPacketParser.TryParse(ancStr, out var ev1));
        var parsedAnc = Assert.IsType<Aeris.Core.Protocol.AacpParsedEvent.AdaptiveNoiseStrengthChanged>(ev1);
        Assert.Equal(73, parsedAnc.Level);

        byte[] chime = Aeris.Core.Protocol.AacpPacketBuilder.BuildSetChimeVolume(65);
        Assert.True(Aeris.Core.Protocol.AacpPacketParser.TryParse(chime, out var ev2));
        var parsedChime = Assert.IsType<Aeris.Core.Protocol.AacpParsedEvent.ChimeVolumeChanged>(ev2);
        Assert.Equal(65, parsedChime.Level);

        byte[] oneBud = Aeris.Core.Protocol.AacpPacketBuilder.BuildSetOneBudAnc(true);
        Assert.True(Aeris.Core.Protocol.AacpPacketParser.TryParse(oneBud, out var ev3));
        var parsedOneBud = Assert.IsType<Aeris.Core.Protocol.AacpParsedEvent.OneBudAncChanged>(ev3);
        Assert.True(parsedOneBud.Enabled);

        byte[] rename = Aeris.Core.Protocol.AacpPacketBuilder.BuildRenameDevice("AirPods Pro");
        Assert.Equal(0x1A, rename[4]);
        Assert.Equal(0x00, rename[5]);
        Assert.Equal(0x01, rename[6]);
        Assert.Equal(11, rename[7]);
    }
}

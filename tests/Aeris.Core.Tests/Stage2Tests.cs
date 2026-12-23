using Aeris.Core.Models;
using Aeris.Core.Protocol;
using Aeris.Core.Services;
using Xunit;

namespace Aeris.Core.Tests;

public sealed class Stage2Tests
{
    private sealed class QueueTransport : IListeningModeTransport
    {
        public bool IsConnected { get; set; } = true;
        public List<ListeningMode> Sent { get; } = [];
        public Task<bool> SendListeningModeAsync(ListeningMode mode, CancellationToken cancellationToken)
        {
            Sent.Add(mode);
            return Task.FromResult(IsConnected);
        }
    }

    [Fact]
    public void PressSpeed_HoldDuration_StemModes_RoundTripPacketBuildAndParse()
    {
        byte[] ps = AacpPacketBuilder.BuildSetPressSpeed(PressSpeed.Slowest);
        Assert.Equal(0x17, ps[6]);
        Assert.Equal(2, ps[7]);
        Assert.True(AacpPacketParser.TryParse(ps, out var ev1));
        Assert.Equal(PressSpeed.Slowest, Assert.IsType<AacpParsedEvent.PressSpeedChanged>(ev1).Speed);

        byte[] hd = AacpPacketBuilder.BuildSetHoldDuration(HoldDuration.Shorter);
        Assert.Equal(0x18, hd[6]);
        Assert.Equal(1, hd[7]);
        Assert.True(AacpPacketParser.TryParse(hd, out var ev2));
        Assert.Equal(HoldDuration.Shorter, Assert.IsType<AacpParsedEvent.HoldDurationChanged>(ev2).Duration);

        // StemModes (0x09 id 0x1A) must NEVER be confused with Rename (opcode 0x001A)
        var mask = StemModes.NoiseCancellation | StemModes.Transparency | StemModes.Adaptive;
        byte[] sm = AacpPacketBuilder.BuildSetStemModes(mask);
        Assert.Equal(0x09, sm[4]);
        Assert.Equal(0x00, sm[5]);
        Assert.Equal(0x1A, sm[6]);
        Assert.Equal((byte)0x0E, sm[7]);
        Assert.True(AacpPacketParser.TryParse(sm, out var ev3));
        Assert.Equal(mask, Assert.IsType<AacpParsedEvent.StemModesChanged>(ev3).Modes);

        // Fewer than 2 modes rejected
        Assert.False(AacpPacketBuilder.IsValidStemModes(StemModes.NoiseCancellation));
        Assert.Throws<ArgumentOutOfRangeException>(() => AacpPacketBuilder.BuildSetStemModes(StemModes.Off));
    }

    [Fact]
    public void StemModesPolicy_EnforcesModelCapabilitiesAndAllowOff()
    {
        var pro2Caps = DeviceCapabilitiesService.GetCapabilities(AirPodsModel.AirPodsPro2UsbC);
        var pro1Caps = DeviceCapabilitiesService.GetCapabilities(AirPodsModel.AirPodsPro1);

        // Pro 1 lacks Adaptive: requesting Adaptive + ANC leaves only 1 valid mode -> rejected
        Assert.False(StemModesPolicy.TryValidate(StemModes.Adaptive | StemModes.NoiseCancellation, pro1Caps, allowOff: true, out _, out var err));
        Assert.Equal("minimum-two-modes-required", err);

        // Pro 2 with AllowOff=false drops Off from Off+ANC -> falls back to ANC+Transparency
        var enforced = StemModesPolicy.EnforceConstraints(StemModes.Off | StemModes.NoiseCancellation, pro2Caps, allowOff: false);
        Assert.Equal(StemModes.NoiseCancellation | StemModes.Transparency, enforced);
    }

    [Fact]
    public async Task NoiseControlCoordinator_TenRapidSwitchesAndPhysicalStemOverride()
    {
        var transport = new QueueTransport();
        var coord = new NoiseControlCoordinator(TimeSpan.FromMilliseconds(2000));
        coord.AttachTransport(transport);
        coord.ApplyDeviceConfirmation(ListeningMode.Off);

        // Fire 10 rapid mode changes
        ListeningMode[] seq =
        [
            ListeningMode.Transparency, ListeningMode.NoiseCancellation, ListeningMode.Adaptive,
            ListeningMode.Transparency, ListeningMode.NoiseCancellation, ListeningMode.Off,
            ListeningMode.Adaptive, ListeningMode.Transparency, ListeningMode.NoiseCancellation,
            ListeningMode.Adaptive
        ];

        var tasks = seq.Select(m => coord.RequestModeAsync(m)).ToList();
        Assert.Equal(ListeningMode.Adaptive, coord.EffectiveMode);

        // Stale intermediate echo for Transparency must NOT revert EffectiveMode from newest Adaptive
        coord.ApplyDeviceConfirmation(ListeningMode.Transparency);
        Assert.Equal(ListeningMode.Adaptive, coord.EffectiveMode);

        // Final confirmation settles cleanly and remembers PreviousConfirmedMode
        coord.ApplyDeviceConfirmation(ListeningMode.Adaptive);
        await Task.WhenAll(tasks);
        Assert.Equal(ListeningMode.Adaptive, coord.ConfirmedMode);
        Assert.Null(coord.PendingMode);
        Assert.Equal(ListeningMode.Transparency, coord.PreviousConfirmedMode);

        // Physical stem hold changes device to NoiseCancellation directly
        coord.ApplyDeviceConfirmation(ListeningMode.NoiseCancellation);
        Assert.Equal(ListeningMode.NoiseCancellation, coord.ConfirmedMode);
        Assert.Equal(ListeningMode.Adaptive, coord.PreviousConfirmedMode);
    }

    [Fact]
    public void MultiPairSettings_AreIsolatedByNormalizedBluetoothAddress()
    {
        var settings = new AppSettings { ConversationDuckLevelPercent = 30 };
        var pairA = settings.GetOrCreatePairSettings("AA:BB:CC:DD:EE:01");
        pairA.ConversationDuckLevelPercent = 20;
        pairA.EarPauseMode = EarPauseMode.OnOneBudRemoved;

        var pairB = settings.GetOrCreatePairSettings("AA:BB:CC:DD:EE:02");
        Assert.Equal(30, pairB.ConversationDuckLevelPercent);
        Assert.Equal(EarPauseMode.OnBothBudsRemoved, pairB.EarPauseMode);

        // Same pair with different formatting retrieves exact same isolated profile
        var pairAAgain = settings.GetOrCreatePairSettings("aabbccddeE01");
        Assert.Equal(20, pairAAgain.ConversationDuckLevelPercent);
        Assert.Equal(EarPauseMode.OnOneBudRemoved, pairAAgain.EarPauseMode);
    }

    [Fact]
    public void BatteryAggregator_TracksTimestampsAndAllowsFallbackAfterExpiry()
    {
        var agg = new BatteryAggregator();
        var t0 = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var b1 = agg.ApplyAacpReading(83, 81, 60, null, false, false, true, false, t0);
        Assert.Equal(BatteryDataSource.Aacp, b1.Source);
        Assert.Equal(1, b1.PrecisionStep);
        Assert.False(b1.IsStale(t0.AddMinutes(5)));

        // Within 10 min, coarse BLE must NOT overwrite 1% AACP
        var b2 = agg.ApplyBleContinuityReading(80, 80, 60, false, false, true, false, t0.AddMinutes(3), isAacpChannelLive: false);
        Assert.Equal(83, b2.LeftPercent);
        Assert.Equal(BatteryDataSource.Aacp, b2.Source);

        // After 11 min without live AACP, stale reading allows approximate BLE update
        Assert.True(b2.IsStale(t0.AddMinutes(11)));
        var b3 = agg.ApplyBleContinuityReading(70, 70, 50, false, false, false, false, t0.AddMinutes(11), isAacpChannelLive: false);
        Assert.Equal(70, b3.LeftPercent);
        Assert.Equal(BatteryDataSource.BleContinuity, b3.Source);
        Assert.True(b3.IsApproximate);
    }

    [Fact]
    public void HotkeyRegistryPlanner_DetectsWindowsReservedAndInternalDuplicates()
    {
        var existing = new Dictionary<HotkeyActionKind, string>
        {
            [HotkeyActionKind.CycleListeningMode] = "Ctrl+Alt+N",
            [HotkeyActionKind.ConnectLast] = "Ctrl+Alt+C"
        };

        var reserved = HotkeyRegistryPlanner.ValidateAssignment(HotkeyActionKind.ModeOff, "Win+L", existing);
        Assert.Equal(HotkeyConflictKind.ReservedByWindows, reserved.Conflict);

        var dup = HotkeyRegistryPlanner.ValidateAssignment(HotkeyActionKind.ModeNoiseCancellation, "alt+ctrl+n", existing);
        Assert.Equal(HotkeyConflictKind.DuplicateInAeris, dup.Conflict);
        Assert.Equal(HotkeyActionKind.CycleListeningMode, dup.ConflictingAction);

        // ConnectLast + DisconnectActive intentionally allowed to share one key as toggle
        var allowedToggle = HotkeyRegistryPlanner.ValidateAssignment(HotkeyActionKind.DisconnectActive, "Ctrl+Alt+C", existing);
        Assert.Equal(HotkeyConflictKind.None, allowedToggle.Conflict);
    }

    [Fact]
    public void LocalizationCatalog_ValidatesRuEnPacksAndDetectsPlaceholderMismatch()
    {
        var cat = new LocalizationCatalog();
        string localesDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Aeris.App", "locales"));
        int loaded = cat.LoadFromDirectory(localesDir);
        Assert.True(loaded >= 2);

        var reportRu = cat.ValidatePack("en", "ru");
        Assert.True(reportRu.IsValid, $"Missing: {string.Join(",", reportRu.MissingKeys)} Mismatch: {string.Join(",", reportRu.PlaceholderMismatches)}");

        var reportEn = cat.ValidatePack("ru", "en");
        Assert.True(reportEn.IsValid);

        // Deliberate placeholder mismatch must be caught
        cat.RegisterPack("broken", new Dictionary<string, string>
        {
            ["HotkeyDuplicateConflict"] = "Broken string without placeholder"
        });
        var broken = cat.ValidatePack("en", "broken");
        Assert.False(broken.IsValid);
        Assert.Contains("HotkeyDuplicateConflict", broken.PlaceholderMismatches);
    }
}

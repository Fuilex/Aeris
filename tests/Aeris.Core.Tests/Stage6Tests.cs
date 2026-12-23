using Aeris.Core.Models;
using Aeris.Core.Services;
using Xunit;

namespace Aeris.Core.Tests;

public sealed class Stage6Tests
{
    [Fact]
    public void A11_A12_EqPresetLibrary_RateLimiterAndHoldCompareWorkSafely()
    {
        var lib = new EqPresetLibrary(EqPresetLibrary.CreateBuiltInPresets());
        var custom = lib.SavePreset("My Pro Curve", new CustomEqSettings(CustomEqMode.Custom, 72, 54, 65), AirPodsModel.AirPodsPro2UsbC);
        Assert.True(lib.ToggleFavorite(custom.Id));
        Assert.True(lib.RenamePreset(custom.Id, "Pro 2 Warm"));
        var copy = lib.DuplicatePreset(custom.Id);
        Assert.NotNull(copy);

        var forPro2 = lib.GetForModel(AirPodsModel.AirPodsPro2UsbC);
        Assert.Equal("Pro 2 Warm", forPro2[0].Name); // Favorites sort first

        string json = lib.SerializeJson();
        var reloaded = EqPresetLibrary.DeserializeJson(json);
        Assert.Equal(lib.All.Count, reloaded.All.Count);

        // Rate-limiter guarantees final resting value is flushed
        var rl = new EqRateLimitedDispatcher(TimeSpan.FromMilliseconds(100));
        var t0 = DateTimeOffset.UtcNow;
        Assert.NotNull(rl.Submit(new CustomEqSettings(CustomEqMode.Custom, 60, 50, 50), t0));
        Assert.Null(rl.Submit(new CustomEqSettings(CustomEqMode.Custom, 75, 50, 50), t0.AddMilliseconds(20)));
        var finalSent = rl.FlushFinal(t0.AddMilliseconds(40));
        Assert.Equal(75, finalSent?.Low);

        // Hold-to-Compare A/B never sticks on interrupt
        var cmp = new EqComparisonController();
        var edited = new CustomEqSettings(CustomEqMode.Custom, 70, 55, 62);
        var baseline = cmp.BeginHoldCompare(edited, CustomEqSettings.Default);
        Assert.Equal(CustomEqMode.Recommended, baseline?.Mode);
        Assert.True(cmp.IsComparing);
        var restored = cmp.AbortOnInterrupt();
        Assert.Equal(edited, restored);
        Assert.False(cmp.IsComparing);
    }

    [Fact]
    public void A13_GameChatBalance_AttenuatesWithoutBoostingAndAvoidsDoubleDucking()
    {
        var bal = new GameChatBalanceController { IsEnabled = true };
        bal.SetBalance(0.6f); // Favor Chat -> attenuate Game

        var plan = bal.ComputePlan(
            [("cs2.exe", 0.80f), ("discord.exe", 0.60f)],
            conversationDuckFactor: 0.30f);

        var game = plan.Single(x => x.Group == BalanceGroup.Game);
        var chat = plan.Single(x => x.Group == BalanceGroup.Chat);

        // Chat must NEVER boost above its 0.60 baseline
        Assert.Equal(0.60f, chat.TargetVolume01, 3);
        // Game takes min(balanceFactor=0.49, convFactor=0.30) = 0.30 -> 0.80 * 0.30 = 0.24 (not 0.49 * 0.30!)
        Assert.InRange(game.TargetVolume01, 0.23f, 0.25f);
    }

    [Fact]
    public void A17_SleepTimer_FadesPausesRestoresAndRespectsManualOverrideAndCalls()
    {
        var st = new SleepTimerEngine();
        var t0 = new DateTimeOffset(2026, 12, 22, 22, 0, 0, TimeSpan.Zero);
        st.StartMinutes(15, t0, fadeSeconds: 10);

        // During call: does not fade or pause
        var duringCall = st.Tick(t0.AddMinutes(15), isCallActive: true, isAirPodsOutputActive: true);
        Assert.False(duringCall.ShouldPauseMediaNow);

        // 5 seconds remaining -> FadingOut with smooth < 1 multiplier
        var fade = st.Tick(t0.AddMinutes(15).AddSeconds(-5), isCallActive: false, isAirPodsOutputActive: true);
        Assert.Equal(SleepTimerPhase.FadingOut, fade.Phase);
        Assert.NotNull(fade.FadeMultiplier01);
        Assert.True(fade.FadeMultiplier01 < 0.5f);

        // Deadline reached -> pause + restore baseline
        var done = st.Tick(t0.AddMinutes(15), isCallActive: false, isAirPodsOutputActive: true);
        Assert.Equal(SleepTimerPhase.Completed, done.Phase);
        Assert.True(done.ShouldPauseMediaNow);
        Assert.True(done.ShouldRestoreBaselineNow);

        // End of track triggers immediately on track key change
        st.StartEndOfTrack("Track A");
        Assert.False(st.Tick(t0, false, true, "Track A").ShouldPauseMediaNow);
        Assert.True(st.Tick(t0.AddSeconds(5), false, true, "Track B").ShouldPauseMediaNow);
    }

    [Fact]
    public void A18_BatteryForecast_FiltersSourceSwitchesAndReturnsHonestRange()
    {
        var fc = new BatteryForecastService();
        var t = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

        // Too few samples -> Collecting data
        fc.AddSample(new(t, 100, ListeningMode.NoiseCancellation, BatteryDataSource.Aacp, false));
        Assert.False(fc.Estimate(95, ListeningMode.NoiseCancellation).HasEnoughData);

        // Mixed BLE sample must be ignored
        fc.AddSample(new(t.AddMinutes(10), 80, ListeningMode.NoiseCancellation, BatteryDataSource.BleContinuity, false));

        // 4 clean AACP intervals at ~20%/hr drain
        fc.AddSample(new(t.AddMinutes(30), 90, ListeningMode.NoiseCancellation, BatteryDataSource.Aacp, false));
        fc.AddSample(new(t.AddMinutes(60), 80, ListeningMode.NoiseCancellation, BatteryDataSource.Aacp, false));
        fc.AddSample(new(t.AddMinutes(90), 70, ListeningMode.NoiseCancellation, BatteryDataSource.Aacp, false));
        fc.AddSample(new(t.AddMinutes(120), 60, ListeningMode.NoiseCancellation, BatteryDataSource.Aacp, false));

        var est = fc.Estimate(60, ListeningMode.NoiseCancellation);
        Assert.True(est.HasEnoughData);
        Assert.NotNull(est.MinMinutesRemaining);
        Assert.NotNull(est.MaxMinutesRemaining);
        Assert.InRange(est.MinMinutesRemaining!.Value, 120, 200);
        Assert.True(est.MaxMinutesRemaining >= est.MinMinutesRemaining);
    }

    [Fact]
    public void A19_A20_A21_BatteryAlertsChargingCheckAndUsageHistory()
    {
        var t0 = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var alerts = new BatteryAlertEngine();
        var bat = new BatteryStatus
        {
            LeftPercent = 70,
            RightPercent = 50,
            CasePercent = 12,
            LeftUpdatedAt = t0,
            RightUpdatedAt = t0
        };

        // Forced single-side mic must NOT fire L/R imbalance warning; low case SHOULD fire once
        var a1 = alerts.Evaluate(bat, false, EarDetectionState.InEar, EarDetectionState.InEar, MicrophoneMode.AlwaysRight, t0);
        Assert.Contains(a1, x => x.Kind == "case-low");
        Assert.DoesNotContain(a1, x => x.Kind == "lr-imbalance");

        // Automatic mic sustained 16 min -> fires L/R imbalance; case alert stays latched (no spam)
        alerts.Evaluate(bat, false, EarDetectionState.InEar, EarDetectionState.InEar, MicrophoneMode.Automatic, t0);
        var a2 = alerts.Evaluate(bat, false, EarDetectionState.InEar, EarDetectionState.InEar, MicrophoneMode.Automatic, t0.AddMinutes(16));
        Assert.Contains(a2, x => x.Kind == "lr-imbalance");
        Assert.DoesNotContain(a2, x => x.Kind == "case-low");

        // A20: Charging seating check with fresh opposite-bud readings
        var chg = new ChargingCheckEngine { TargetChargePercent = 80 };
        var caseBat = new BatteryStatus
        {
            LeftPercent = 82,
            RightPercent = 45,
            IsLeftCharging = true,
            IsRightCharging = false,
            LeftUpdatedAt = t0,
            RightUpdatedAt = t0
        };
        var cRes0 = chg.Evaluate(caseBat, EarDetectionState.InCase, EarDetectionState.InCase, t0);
        Assert.True(cRes0.TargetChargeReached);
        Assert.False(cRes0.SeatingWarningActive); // Not sustained for 3m yet
        var cRes = chg.Evaluate(caseBat with { LeftUpdatedAt = t0.AddMinutes(4), RightUpdatedAt = t0.AddMinutes(4) },
            EarDetectionState.InCase, EarDetectionState.InCase, t0.AddMinutes(4));
        Assert.True(cRes.SeatingWarningActive);
        Assert.False(cRes.TargetChargeReached); // Anti-spam latched

        // A21: Usage history records aggregate durations and clears cleanly
        var hist = new UsageHistoryService();
        hist.RecordTick(t0, 60, isWorn: true, isPlayingAudio: true, isInCall: false, ListeningMode.NoiseCancellation);
        Assert.Single(hist.GetRecentDays(7));
        Assert.Equal(60, hist.GetRecentDays(7)[0].AncSeconds);
        hist.ClearAll();
        Assert.Empty(hist.GetRecentDays(7));
    }

    [Fact]
    public void A22_FindMySafetyGuard_BlocksInEarAndUnknownForHearingSafety()
    {
        // Refused when bud is InEar
        Assert.False(FindMySafetyGuard.Evaluate(true, false, EarDetectionState.InEar, EarDetectionState.OutOfEar, FindMyChannelTarget.Left).Allowed);
        Assert.False(FindMySafetyGuard.Evaluate(true, false, EarDetectionState.InEar, EarDetectionState.OutOfEar, FindMyChannelTarget.Both).Allowed);
        // Allowed on the OTHER bud that IS confirmed OutOfEar
        Assert.True(FindMySafetyGuard.Evaluate(true, false, EarDetectionState.InEar, EarDetectionState.OutOfEar, FindMyChannelTarget.Right).Allowed);
        // Refused when sensor state is Unknown
        Assert.False(FindMySafetyGuard.Evaluate(true, false, EarDetectionState.Unknown, EarDetectionState.OutOfEar, FindMyChannelTarget.Left).Allowed);
        // Refused when disconnected
        Assert.False(FindMySafetyGuard.Evaluate(false, false, EarDetectionState.OutOfEar, EarDetectionState.OutOfEar, FindMyChannelTarget.Both).Allowed);
    }

    [Fact]
    public void A23_A24_IpcObsSanitizationAndConfigPortabilityExcludeSensitiveData()
    {
        var state = new AirPodsDeviceState
        {
            BluetoothAddress = "AA:BB:CC:DD:EE:FF",
            SerialNumber = "SECRET123456",
            FriendlyName = "AirPods Pro (Danila)",
            ConfirmedListeningMode = ListeningMode.Transparency,
            HeartRateBpm = 72,
            Battery = new BatteryStatus { LeftPercent = 80, RightPercent = 82 }
        };

        string obs = AerisIpcProtocol.FormatObsStatusText(state, micMuted: false, new ObsExportOptions(true, true, true, true));
        Assert.Contains("AirPods Pro (Danila)", obs);
        Assert.Contains("Transparency", obs);
        Assert.DoesNotContain("AA:BB:CC", obs);
        Assert.DoesNotContain("SECRET123456", obs);
        Assert.DoesNotContain("72", obs);

        // Config export strips MAC addresses and rejects corrupt/future versions
        var settings = new AppSettings();
        settings.PerPairSettings["AABBCCDDEEFF"] = new PairProfileSettings { CustomAlias = "Work Pods", ConversationDuckLevelPercent = 25 };
        settings.ScenarioProfiles = DefaultScenarioDrafts.CreateDrafts(true);
        string exported = ConfigPortabilityService.ExportSanitizedJson(settings, EqPresetLibrary.CreateBuiltInPresets());

        Assert.DoesNotContain("AABBCCDDEEFF", exported);
        Assert.Contains("Work Pods", exported);

        var preview = ConfigPortabilityService.PreviewImport(exported, settings);
        Assert.True(preview.IsValid);
        Assert.True(preview.Conflicts.Count > 0);

        Assert.False(ConfigPortabilityService.PreviewImport("{not valid json", settings).IsValid);
        Assert.False(ConfigPortabilityService.PreviewImport("""{"SchemaVersion": 99}""", settings).IsValid);
    }
}

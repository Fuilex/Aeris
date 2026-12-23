using Aeris.Core.Models;
using Aeris.Core.Services;
using Xunit;

namespace Aeris.Core.Tests;

public sealed class Stage3Tests
{
    private sealed class FakeClock
    {
        public DateTimeOffset UtcNow { get; private set; } = new(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan d) => UtcNow += d;
    }

    [Fact]
    public void StateCoordinator_MusicThenCallThenManualStemMode_RestoresVolumeAndPreservesManualMode()
    {
        var clock = new FakeClock();
        var coord = new StateCoordinator(() => clock.UtcNow);

        // Music profile sets ANC and Spotify baseline
        var r1 = coord.AcquireLease(ManagedParameter.ListeningMode, "active", StateOwnerPriority.AppProfile, "music", "Music", "Off", "NoiseCancellation", "spotify-playing");
        Assert.True(r1.Accepted);

        // Call starts: overrides ListeningMode to Transparency and ducks Spotify
        var r2 = coord.AcquireLease(ManagedParameter.ListeningMode, "active", StateOwnerPriority.Call, "call", "Call", "NoiseCancellation", "Transparency", "call-started");
        Assert.True(r2.Accepted);
        var r3 = coord.AcquireLease(ManagedParameter.AppSessionVolume, "spotify", StateOwnerPriority.Call, "call", "Call", "1.00", "0.20", "call-duck");
        Assert.True(r3.Accepted);

        // User physically switches listening mode via AirPods stem to Off mid-call!
        coord.RecordManualOverride(ManagedParameter.ListeningMode, "active", "Off");

        // Call ends: Spotify volume MUST restore to 1.00, ListeningMode MUST preserve user's Off!
        var volRel = coord.ReleaseLease(ManagedParameter.AppSessionVolume, "spotify", "call");
        Assert.True(volRel.ShouldRestore);
        Assert.Equal("1.00", volRel.RestoreValue);

        var modeRel = coord.ReleaseLease(ManagedParameter.ListeningMode, "active", "call");
        Assert.False(modeRel.ShouldRestore);
        Assert.Equal("preserved-manual-override", modeRel.Reason);
    }

    [Fact]
    public void StateCoordinator_NeverCompoundsDuckFactors_AndSupportsTargetedUndoAndPause()
    {
        var clock = new FakeClock();
        var coord = new StateCoordinator(() => clock.UtcNow);

        // Combining 0.30 and 0.50 duck factors takes min(0.30, 0.50) = 0.30, NEVER 0.15!
        Assert.Equal(0.30f, StateCoordinator.CombineDuckFactorsWithoutCompounding(0.30f, 0.50f), precision: 3);

        var applied = coord.AcquireLease(ManagedParameter.ListeningMode, "active", StateOwnerPriority.AppProfile, "rule-1", "Night", "Transparency", "NoiseCancellation", "schedule");
        Assert.True(applied.Accepted);
        Assert.NotNull(applied.AuditEntryId);

        // Undo reverts ONLY that rule's change
        var undone = coord.UndoAuditEntry(applied.AuditEntryId!.Value);
        Assert.True(undone.ShouldRestore);
        Assert.Equal("Transparency", undone.RestoreValue);

        // Pause rules for 1 hour blocks subsequent automated rules until expiry
        coord.PauseAutomations(TimeSpan.FromHours(1));
        var blocked = coord.AcquireLease(ManagedParameter.ListeningMode, "active", StateOwnerPriority.AppProfile, "rule-2", "Work", "Transparency", "Adaptive", "work");
        Assert.False(blocked.Accepted);
        Assert.Equal("automations-paused", blocked.Reason);

        clock.Advance(TimeSpan.FromHours(1).Add(TimeSpan.FromSeconds(1)));
        var allowed = coord.AcquireLease(ManagedParameter.ListeningMode, "active", StateOwnerPriority.AppProfile, "rule-2", "Work", "Transparency", "Adaptive", "work");
        Assert.True(allowed.Accepted);
    }

    [Fact]
    public void HoldTransparency_PreservesManualVolume_DegradesGracefullyWithoutTransparency_AndGuardsSleep()
    {
        var clock = new FakeClock();
        var coord = new StateCoordinator(() => clock.UtcNow);
        var hold = new HoldTransparencyController(coord, () => clock.UtcNow);
        var pro2 = DeviceCapabilitiesService.GetCapabilities(AirPodsModel.AirPodsPro2UsbC);

        // Hold activates Transparency + duck 0.60 -> 0.21
        var on = hold.BeginHold(pro2, ListeningMode.NoiseCancellation, 0.60f, isMuted: false, duckPercent: 35);
        Assert.True(on.ShouldSetListeningMode);
        Assert.Equal(ListeningMode.Transparency, on.TargetListeningMode);
        Assert.True(on.ShouldSetVolume);
        Assert.Equal(0.21f, on.TargetVolume!.Value, precision: 3);

        // User manually changes volume during hold -> on release, restore ONLY listening mode!
        coord.RecordManualOverride(ManagedParameter.MasterVolume, "active", "0.500");
        var off = hold.Release("key-up");
        Assert.True(off.ShouldSetListeningMode);
        Assert.Equal(ListeningMode.NoiseCancellation, off.TargetListeningMode);
        Assert.False(off.ShouldSetVolume);

        // Lost KeyUp / sleep: safety watchdog auto-releases
        coord.ClearManualOverride(ManagedParameter.MasterVolume, "active");
        hold.TriggerTimed(15, pro2, ListeningMode.NoiseCancellation, 0.60f, isMuted: false);
        clock.Advance(TimeSpan.FromSeconds(16));
        var timedOut = hold.CheckTimeout();
        Assert.NotNull(timedOut);
        Assert.False(hold.IsActive);

        // AirPods 2 (no Transparency): degrades to duck-only!
        var ap2 = DeviceCapabilitiesService.GetCapabilities(AirPodsModel.AirPods2);
        var duckOnly = hold.BeginHold(ap2, null, 0.80f, isMuted: false, duckPercent: 50);
        Assert.False(duckOnly.ShouldSetListeningMode);
        Assert.True(duckOnly.ShouldSetVolume);
        Assert.Equal(0.40f, duckOnly.TargetVolume!.Value, precision: 3);
    }

    [Fact]
    public void AppSessionClassifier_SpotifyPlusDiscord_DuckMusicOnlyKeepsDiscordUntouched()
    {
        var sessions = new List<AppAudioSessionGroup>
        {
            new("spotify", "Spotify", 0.80f, false, true, 1, IsMusicApp: true, IsCommunicationApp: false),
            new("discord", "Discord", 1.00f, false, true, 2, IsMusicApp: false, IsCommunicationApp: true),
            new("chrome", "Chrome", 0.70f, false, true, 4, IsMusicApp: false, IsCommunicationApp: false)
        };

        var musicTargets = AppSessionClassifier.SelectSessionsForConversationDuck(
            sessions, ConversationActionMode.DuckMusicOnly, null, ["discord"]);
        Assert.Single(musicTargets);
        Assert.Equal("spotify", musicTargets[0].AppId);

        // When Spotify is NOT playing, DuckMusicOnly returns empty (never falls back to master!)
        var onlyDiscord = new List<AppAudioSessionGroup>
        {
            new("discord", "Discord", 1.00f, false, true, 2, IsMusicApp: false, IsCommunicationApp: true)
        };
        var none = AppSessionClassifier.SelectSessionsForConversationDuck(
            onlyDiscord, ConversationActionMode.DuckMusicOnly, null, ["discord"]);
        Assert.Empty(none);
    }

    [Fact]
    public void AutomationRuleEngine_SupportsEnterExitDelaysCooldownsPreviewAnd20RapidCycles()
    {
        var clock = new FakeClock();
        var coord = new StateCoordinator(() => clock.UtcNow);
        var engine = new AutomationRuleEngine(coord, () => clock.UtcNow);

        var rules = new List<AutomationRule>
        {
            new()
            {
                Id = "r-music",
                Name = "Spotify ANC",
                IsEnabled = true,
                Priority = 40,
                Trigger = AutomationTriggerKind.AppAudioActive,
                TriggerAppId = "spotify",
                EnterDelaySeconds = 2,
                ExitDelaySeconds = 2,
                SetListeningMode = ListeningMode.NoiseCancellation,
                RestoreOnExit = true
            }
        };

        var playingCtx = new AutomationContextSnapshot(true, "AA:BB", EarDetectionState.InEar, EarDetectionState.InEar, 80, false, ["spotify"], clock.UtcNow, ListeningMode.Transparency);
        var idleCtx = playingCtx with { ActiveAudioAppIds = [] };

        // Dry-run preview matches without mutating state
        var preview = engine.Preview(rules, playingCtx);
        Assert.Single(preview);
        Assert.Empty(engine.ActiveRuleIds);

        // Enter delay honored
        Assert.Empty(engine.Evaluate(rules, playingCtx));
        clock.Advance(TimeSpan.FromSeconds(3));
        var entered = engine.Evaluate(rules, playingCtx);
        Assert.Single(entered);
        Assert.Equal(ListeningMode.NoiseCancellation, entered[0].TargetListeningMode);

        // Exit delay honored -> restores Transparency
        Assert.Empty(engine.Evaluate(rules, idleCtx));
        clock.Advance(TimeSpan.FromSeconds(3));
        var exited = engine.Evaluate(rules, idleCtx);
        Assert.Single(exited);
        Assert.Equal(ListeningMode.Transparency, exited[0].TargetListeningMode);

        // 20 rapid alternations leave zero leaked active leases or crash
        for (int i = 0; i < 20; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(3));
            engine.Evaluate(rules, i % 2 == 0 ? playingCtx : idleCtx);
        }
        Assert.Empty(engine.ActiveRuleIds);
    }

    [Fact]
    public void DefaultScenarioDrafts_AreDisabledByDefaultAndNeverAutoActivate()
    {
        var drafts = DefaultScenarioDrafts.CreateDrafts(isEn: false);
        Assert.Equal(6, drafts.Count);
        Assert.All(drafts, d => Assert.False(d.IsEnabled));
        Assert.All(drafts, d => Assert.True(d.IsBuiltInDraft));
    }
}

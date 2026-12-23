using Aeris.Core.Models;
using Aeris.Core.Protocol;
using Aeris.Core.Services;
using Xunit;

namespace Aeris.Core.Tests;

public sealed class Stage1Tests
{
    private sealed class FakeClock
    {
        public DateTimeOffset UtcNow { get; private set; } = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan delta) => UtcNow += delta;
    }

    private sealed class FakeVolumeBackend : IConversationVolumeBackend
    {
        public Dictionary<string, (float Level, bool Muted, bool Active)> Endpoints { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string EndpointId, float Level)> Writes { get; } = [];
        public bool CallActive { get; set; }

        public bool TryGetEndpointVolume(string endpointId, out float level, out bool isMuted)
        {
            if (Endpoints.TryGetValue(endpointId, out var ep) && ep.Active)
            {
                level = ep.Level;
                isMuted = ep.Muted;
                return true;
            }
            level = 0f;
            isMuted = false;
            return false;
        }

        public bool TrySetEndpointVolume(string endpointId, float level01, out string result)
        {
            if (!Endpoints.TryGetValue(endpointId, out var ep) || !ep.Active)
            {
                result = "endpoint-gone";
                return false;
            }
            if (ep.Muted)
            {
                result = "skipped-muted";
                return false;
            }
            Endpoints[endpointId] = (level01, ep.Muted, ep.Active);
            Writes.Add((endpointId, level01));
            result = $"ok:{level01:0.00}";
            return true;
        }

        public bool IsCallActive() => CallActive;
    }

    private static void StepEngine(ConversationDuckerEngine engine, FakeClock clock, int totalMs, int stepMs = 20)
    {
        int elapsed = 0;
        while (elapsed < totalMs)
        {
            int dt = Math.Min(stepMs, totalMs - elapsed);
            clock.Advance(TimeSpan.FromMilliseconds(dt));
            engine.Tick();
            elapsed += dt;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(9)]
    public void ConversationLevel_ValidSyntheticFrame_ParsesExpectedLevel(byte expectedLevel)
    {
        byte[] frame = [0x04, 0x00, 0x04, 0x00, 0x4B, 0x00, 0x00, 0x00, 0x00, expectedLevel];
        Assert.True(AacpPacketParser.TryParse(frame, out var ev));
        var levelEv = Assert.IsType<AacpParsedEvent.ConversationLevelChanged>(ev);
        Assert.Equal(expectedLevel, levelEv.Level);
    }

    [Fact]
    public void ConversationLevel_InvalidTruncatedOrOutOfRangeFrames_SafelyIgnored()
    {
        byte[][] badFrames =
        [
            [0x04, 0x00, 0x04, 0x00, 0x4B, 0x00],                         // 6 bytes (missing payload)
            [0x04, 0x00, 0x04, 0x00, 0x4B, 0x00, 0x00, 0x00, 0x00],       // 9 bytes (truncated)
            [0x01, 0x00, 0x04, 0x00, 0x4B, 0x00, 0x00, 0x00, 0x00, 0x02], // wrong header
            [0x04, 0x00, 0x04, 0x00, 0x4B, 0x00, 0x00, 0x00, 0x00, 0x00], // level 0
            [0x04, 0x00, 0x04, 0x00, 0x4B, 0x00, 0x00, 0x00, 0x00, 0x0A], // level 10
            [0x04, 0x00, 0x04, 0x00, 0x4B, 0x00, 0x00, 0x00, 0x00, 0xFF], // level 255
        ];

        foreach (var frame in badFrames)
        {
            Assert.False(AacpPacketParser.TryParse(frame, out var ev));
            Assert.Null(ev);
        }
    }

    [Fact]
    public void ChimeVolume_SetsByte8To0x50_WithoutAffectingNeighborCommands()
    {
        byte[] chime = AacpPacketBuilder.BuildSetChimeVolume(80);
        Assert.Equal(11, chime.Length);
        Assert.Equal(0x1F, chime[6]);
        Assert.Equal(80, chime[7]);
        Assert.Equal(0x50, chime[8]);
        Assert.Equal(0x00, chime[9]);
        Assert.Equal(0x00, chime[10]);

        byte[] anc = AacpPacketBuilder.BuildSetAdaptiveNoiseStrength(80);
        Assert.Equal(0x2E, anc[6]);
        Assert.Equal(80, anc[7]);
        Assert.Equal(0x00, anc[8]);
    }

    [Fact]
    public void ConversationDucker_Sequence_1_2_2_4_7_9_Ducks60To18AndRestores60Once()
    {
        var clock = new FakeClock();
        var backend = new FakeVolumeBackend();
        backend.Endpoints["airpods-1"] = (0.60f, false, true);

        var engine = new ConversationDuckerEngine(backend, () => clock.UtcNow);
        engine.UpdateOptions(new ConversationDuckerOptions { DuckPercent = 30, DuckRampMs = 200, RestoreRampMs = 400 });
        engine.BindEndpoint("airpods-1", "AirPods Pro", 1);

        // 1 -> duck 60% -> 18%
        engine.OnConversationLevel(1, "airpods-1", 1);
        StepEngine(engine, clock, 220);
        Assert.Equal(0.18f, backend.Endpoints["airpods-1"].Level, precision: 3);
        Assert.Equal(ConversationEpisodeState.Ducked, engine.State);

        // Repeated 2 -> 2 must NOT compound duck to 5.4%
        engine.OnConversationLevel(2, "airpods-1", 1);
        StepEngine(engine, clock, 200);
        engine.OnConversationLevel(2, "airpods-1", 1);
        StepEngine(engine, clock, 200);
        Assert.Equal(0.18f, backend.Endpoints["airpods-1"].Level, precision: 3);

        // 4 -> recovery step 2/6: 0.18 + 0.42 * 2/6 = 0.32
        engine.OnConversationLevel(4, "airpods-1", 1);
        StepEngine(engine, clock, 300);
        Assert.Equal(0.32f, backend.Endpoints["airpods-1"].Level, precision: 3);

        // 7 -> recovery step 5/6: 0.18 + 0.42 * 5/6 = 0.53
        engine.OnConversationLevel(7, "airpods-1", 1);
        StepEngine(engine, clock, 300);
        Assert.Equal(0.53f, backend.Endpoints["airpods-1"].Level, precision: 3);

        // 9 -> smooth restore back to 0.60 and end Idle
        engine.OnConversationLevel(9, "airpods-1", 1);
        StepEngine(engine, clock, 450);
        Assert.Equal(0.60f, backend.Endpoints["airpods-1"].Level, precision: 3);
        Assert.Equal(ConversationEpisodeState.Idle, engine.State);
    }

    [Fact]
    public void ConversationDucker_2_5_Silence_RestoresAfter2s_And_2_5_1_CancelsTimer()
    {
        var clock = new FakeClock();
        var backend = new FakeVolumeBackend();
        backend.Endpoints["airpods-1"] = (0.60f, false, true);

        var engine = new ConversationDuckerEngine(backend, () => clock.UtcNow);
        engine.BindEndpoint("airpods-1", "AirPods Pro", 1);

        // Part A: 2 -> continuous 5s must NOT trigger 2s quiet timer; then 5 -> 2s silence restores!
        engine.OnConversationLevel(2, "airpods-1", 1);
        StepEngine(engine, clock, 5000, stepMs: 100);
        Assert.Equal(0.18f, backend.Endpoints["airpods-1"].Level, precision: 3);
        Assert.Equal(ConversationEpisodeState.Ducked, engine.State);

        engine.OnConversationLevel(5, "airpods-1", 1);
        StepEngine(engine, clock, 1500, stepMs: 50);
        Assert.Equal(ConversationEpisodeState.Recovering, engine.State);
        Assert.True(backend.Endpoints["airpods-1"].Level < 0.59f);

        // Pass 2000ms quiet deadline + 450ms restore ramp
        StepEngine(engine, clock, 1200, stepMs: 50);
        Assert.Equal(0.60f, backend.Endpoints["airpods-1"].Level, precision: 3);
        Assert.Equal(ConversationEpisodeState.Idle, engine.State);

        // Part B: 2 -> 5 -> 1 cancels quiet timer and keeps ducked
        engine.OnConversationLevel(2, "airpods-1", 1);
        StepEngine(engine, clock, 240);
        Assert.Equal(0.18f, backend.Endpoints["airpods-1"].Level, precision: 3);

        engine.OnConversationLevel(5, "airpods-1", 1);
        StepEngine(engine, clock, 900, stepMs: 50);

        engine.OnConversationLevel(1, "airpods-1", 1);
        StepEngine(engine, clock, 3500, stepMs: 50);
        Assert.Equal(0.18f, backend.Endpoints["airpods-1"].Level, precision: 3);
        Assert.Equal(ConversationEpisodeState.Ducked, engine.State);
    }

    [Fact]
    public void ConversationDucker_ManualVolumeOverrideDuring2_PreservedOn9()
    {
        var clock = new FakeClock();
        var backend = new FakeVolumeBackend();
        backend.Endpoints["airpods-1"] = (0.60f, false, true);

        var engine = new ConversationDuckerEngine(backend, () => clock.UtcNow);
        engine.BindEndpoint("airpods-1", "AirPods Pro", 1);

        engine.OnConversationLevel(2, "airpods-1", 1);
        StepEngine(engine, clock, 240);
        Assert.Equal(0.18f, backend.Endpoints["airpods-1"].Level, precision: 3);

        // User manually raises volume to 45% (non-conversation EventContext)
        backend.Endpoints["airpods-1"] = (0.45f, false, true);
        engine.OnExternalVolumeNotification("airpods-1", 1, 0.45f, false, isAerisConversationContext: false);
        Assert.Equal(ConversationEpisodeState.SuppressedByUser, engine.State);

        // Level 9 arrives later: must keep 45% and return to Idle
        engine.OnConversationLevel(9, "airpods-1", 1);
        StepEngine(engine, clock, 600);
        Assert.Equal(0.45f, backend.Endpoints["airpods-1"].Level, precision: 3);
        Assert.Equal(ConversationEpisodeState.Idle, engine.State);
    }

    [Fact]
    public void ConversationDucker_OutputSwitchAndStaleGeneration_NeverModifiesNewOutput()
    {
        var clock = new FakeClock();
        var backend = new FakeVolumeBackend();
        backend.Endpoints["airpods-1"] = (0.60f, false, true);
        backend.Endpoints["speakers-1"] = (0.85f, false, true);

        var engine = new ConversationDuckerEngine(backend, () => clock.UtcNow);
        engine.BindEndpoint("airpods-1", "AirPods Pro", 1);

        engine.OnConversationLevel(2, "airpods-1", 1);
        StepEngine(engine, clock, 240);
        Assert.Equal(0.18f, backend.Endpoints["airpods-1"].Level, precision: 3);

        // Output switches to speakers (gen 2): restores airpods-1, leaves speakers-1 completely untouched!
        engine.BindEndpoint("speakers-1", "Desktop Speakers", 2, "switch-output");
        Assert.Equal(0.60f, backend.Endpoints["airpods-1"].Level, precision: 3);
        Assert.Equal(0.85f, backend.Endpoints["speakers-1"].Level, precision: 3);

        // Late frame from old generation 1 must be ignored
        engine.OnConversationLevel(2, "airpods-1", 1);
        StepEngine(engine, clock, 300);
        Assert.Equal(0.85f, backend.Endpoints["speakers-1"].Level, precision: 3);
        Assert.Equal("stale-generation", engine.Diagnostics.LastSkipReason);
    }

    [Fact]
    public void ConversationDucker_Guards_CallActive_Muted_Disabled_Suspend_AndIdleRestore()
    {
        var clock = new FakeClock();
        var backend = new FakeVolumeBackend();
        backend.Endpoints["airpods-1"] = (0.50f, true, true); // muted

        var engine = new ConversationDuckerEngine(backend, () => clock.UtcNow);
        engine.BindEndpoint("airpods-1", "AirPods Pro", 1);

        // Muted -> skipped, never unmuted
        engine.OnConversationLevel(1, "airpods-1", 1);
        Assert.True(backend.Endpoints["airpods-1"].Muted);
        Assert.Equal(ConversationEpisodeState.Idle, engine.State);
        Assert.Equal("endpoint-muted", engine.Diagnostics.LastSkipReason);

        // Unmute, test idle level 9 does not touch volume
        backend.Endpoints["airpods-1"] = (0.50f, false, true);
        int writesBefore = backend.Writes.Count;
        engine.OnConversationLevel(9, "airpods-1", 1);
        Assert.Equal(writesBefore, backend.Writes.Count);

        // Active call -> skipped
        backend.CallActive = true;
        engine.OnConversationLevel(1, "airpods-1", 1);
        Assert.Equal(ConversationEpisodeState.Idle, engine.State);
        Assert.Equal("call-active", engine.Diagnostics.LastSkipReason);

        // Call ends -> duck works, then system suspend restores cleanly
        backend.CallActive = false;
        engine.OnConversationLevel(1, "airpods-1", 1);
        StepEngine(engine, clock, 240);
        Assert.Equal(0.15f, backend.Endpoints["airpods-1"].Level, precision: 3);

        engine.OnSuspendOrShutdown("system-suspend");
        Assert.Equal(0.50f, backend.Endpoints["airpods-1"].Level, precision: 3);
        Assert.Equal(ConversationEpisodeState.Idle, engine.State);
        Assert.False(engine.HasPendingTimerOrRamp);
    }

    [Fact]
    public void HardwareSettingState_PendingPreservesToggle_NoBlindRollback_FreshReportWins()
    {
        var now = DateTimeOffset.UtcNow;
        var s = HardwareSettingState<bool>.UnknownState;
        Assert.Null(s.EffectiveValue);

        // Toggle sent: EffectiveValue immediately true (battery report won't snap back)
        s = s.WithPending(true, now, sequence: 1);
        Assert.Equal(SettingSyncStatus.Pending, s.Status);
        Assert.True(s.EffectiveValue);

        // Timeout without echo -> SentUnconfirmed (does NOT blindly roll back!)
        s = s.WithSentUnconfirmed(expectedSequence: 1);
        Assert.Equal(SettingSyncStatus.SentUnconfirmed, s.Status);
        Assert.True(s.EffectiveValue);

        // Device later reports actual value false -> fresh report wins!
        s = s.WithConfirmed(false, now.AddSeconds(5));
        Assert.Equal(SettingSyncStatus.Confirmed, s.Status);
        Assert.False(s.EffectiveValue);
    }

    [Fact]
    public void EarDetectionPauseEngine_BothAndOneBudModes_RespectUnknownAndResumeWindow()
    {
        var clock = new FakeClock();
        var engine = new EarDetectionPauseEngine(() => clock.UtcNow);
        engine.UpdateOptions(new EarPauseOptions
        {
            AutoPauseEnabled = true,
            AutoResumeEnabled = true,
            Mode = EarPauseMode.OnBothBudsRemoved,
            DebounceMs = 500,
            ResumeWindowSeconds = 15
        });

        // Unknown never triggers pause
        engine.UpdateEarState(EarDetectionState.Unknown, EarDetectionState.Unknown, false);
        Assert.False(engine.HasPendingAction);

        // Initial baseline (both in ear) triggers nothing
        engine.UpdateEarState(EarDetectionState.InEar, EarDetectionState.InEar, false);
        Assert.False(engine.HasPendingAction);

        // In OnBothBudsRemoved mode, removing one bud does NOT pause
        engine.UpdateEarState(EarDetectionState.OutOfEar, EarDetectionState.InEar, false);
        Assert.False(engine.HasPendingAction);

        // Removing second bud pauses after debounce
        engine.UpdateEarState(EarDetectionState.OutOfEar, EarDetectionState.OutOfEar, false);
        clock.Advance(TimeSpan.FromMilliseconds(550));
        var d1 = engine.EvaluatePending();
        Assert.Equal(EarPauseActionKind.Pause, d1.Action);
        engine.RecordSessionPausedByAeris("SpotifyAB.SpotifyMusic");

        // Putting bud back within 15s resumes THAT specific session
        clock.Advance(TimeSpan.FromSeconds(5));
        engine.UpdateEarState(EarDetectionState.InEar, EarDetectionState.OutOfEar, false);
        clock.Advance(TimeSpan.FromMilliseconds(550));
        var d2 = engine.EvaluatePending();
        Assert.Equal(EarPauseActionKind.Resume, d2.Action);
        Assert.Equal("SpotifyAB.SpotifyMusic", d2.TargetSessionId);

        // Now switch to OnOneBudRemoved: 2 -> 1 pauses immediately after debounce!
        engine.Reset();
        engine.UpdateOptions(new EarPauseOptions
        {
            AutoPauseEnabled = true,
            AutoResumeEnabled = true,
            Mode = EarPauseMode.OnOneBudRemoved,
            DebounceMs = 500,
            ResumeWindowSeconds = 15
        });
        engine.UpdateEarState(EarDetectionState.InEar, EarDetectionState.InEar, false); // baseline
        engine.UpdateEarState(EarDetectionState.InEar, EarDetectionState.OutOfEar, false); // 2 -> 1
        clock.Advance(TimeSpan.FromMilliseconds(550));
        Assert.Equal(EarPauseActionKind.Pause, engine.EvaluatePending().Action);
        engine.RecordSessionPausedByAeris("SpotifyAB.SpotifyMusic");

        // If user waits > 15s (expired window), reinserting must NOT resume
        clock.Advance(TimeSpan.FromSeconds(20));
        engine.UpdateEarState(EarDetectionState.InEar, EarDetectionState.InEar, false);
        clock.Advance(TimeSpan.FromMilliseconds(550));
        Assert.Equal(EarPauseActionKind.None, engine.EvaluatePending().Action);
    }
}

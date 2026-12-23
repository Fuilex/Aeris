using Aeris.Audio;
using Aeris.Core.Experimental;
using Aeris.Core.Models;
using Xunit;

namespace Aeris.Core.Tests;

public sealed class Stage7Tests
{
    [Fact]
    public void ExperimentalFlag_DefaultsToFalse()
    {
        var settings = new AppSettings();
        Assert.False(settings.ExperimentalFeaturesEnabled);
    }

    [Fact]
    public void X01_HeadGestureDetector_DetectsNodAndShakeAndHonorsCooldown()
    {
        var det = new HeadGestureDetector { IsEnabled = true, CooldownMs = 1500 };
        det.CalibrateNeutral(0f, 0f);

        // Nod sequence: pitch moves -12 to +14 (26 deg span), yaw stays quiet
        Assert.Null(det.Feed(new(100, 0f, 0f)));
        Assert.Null(det.Feed(new(200, -12f, 1f)));
        Assert.Null(det.Feed(new(300, 14f, -1f)));
        var nod = det.Feed(new(400, 2f, 0f));
        Assert.NotNull(nod);
        Assert.Equal(HeadGestureKind.NodAccept, nod!.Value.Kind);

        // Immediate repeat within cooldown is suppressed
        Assert.Null(det.Feed(new(600, -15f, 0f)));
        Assert.Null(det.Feed(new(700, 15f, 0f)));
        Assert.Null(det.Feed(new(800, 0f, 0f)));
        Assert.Null(det.Feed(new(900, 0f, 0f)));

        // After cooldown: Shake sequence (yaw -18 to +18 = 36 deg span)
        Assert.Null(det.Feed(new(2100, 0f, 0f)));
        Assert.Null(det.Feed(new(2200, 1f, -18f)));
        Assert.Null(det.Feed(new(2300, -1f, 18f)));
        var shake = det.Feed(new(2400, 0f, 0f));
        Assert.NotNull(shake);
        Assert.Equal(HeadGestureKind.ShakeDismiss, shake!.Value.Kind);
    }

    [Fact]
    public void X02_SpatialDemoEngine_ProducesDirectionalIldAndFallsBackOnSensorLoss()
    {
        var eng = new SpatialDemoEngine { IsEnabled = true };
        eng.Recenter(0f);
        eng.UpdateHeadYaw(60f, timestampMs: 1000);

        float[] mono = new float[480];
        for (int i = 0; i < mono.Length; i++)
            mono[i] = 0.5f * MathF.Sin(2f * MathF.PI * 440f * i / SpatialDemoEngine.SampleRate);
        float[] stereo = new float[960];

        // Warm up JIT before measuring steady-state render latency
        eng.RenderMonoToBinauralStereo(mono, stereo, nowMs: 1050);
        var stats = eng.RenderMonoToBinauralStereo(mono, stereo, nowMs: 1100);
        Assert.False(stats.IsNeutralFallback);
        Assert.True(stats.LastRenderMicroseconds < 5000.0);

        // Compute L vs R energy: turned right (+60 deg) => left ear louder than right ear
        double lSq = 0, rSq = 0;
        for (int i = 0; i < 480; i++) { lSq += stereo[i * 2] * stereo[i * 2]; rSq += stereo[i * 2 + 1] * stereo[i * 2 + 1]; }
        Assert.True(lSq > rSq * 1.4, $"Expected clear ILD left > right, got L={lSq} R={rSq}");

        // Sensor lost (> 1500 ms stale) => automatic neutral fallback (L == R)
        var fallback = eng.RenderMonoToBinauralStereo(mono, stereo, nowMs: 5000);
        Assert.True(fallback.IsNeutralFallback);
        Assert.Equal(stereo[100], stereo[101]);
    }

    [Fact]
    public void X03_DualOutputSyncEngine_SurvivesSecondOutputDisconnectAndTracksDrift()
    {
        var sync = new DualOutputSyncEngine { GainA = 0.5f, GainB = 0.8f };
        float[] src = [0.4f, 0.4f, 0.4f, 0.4f];
        float[] outA = new float[4];
        float[] outB = new float[4];

        sync.UpdateClockObservation(48480, 48000, 48000); // 10 ms drift
        var t1 = sync.RouteFrame(src, outA, outB);
        Assert.InRange(t1.EstimatedDriftMs, 9.9, 10.1);
        Assert.InRange(outA[0], 0.19f, 0.21f);
        Assert.InRange(outB[0], 0.31f, 0.33f);

        // Second output disconnects -> output A continues cleanly without silence or crash
        sync.OutputBConnected = false;
        var t2 = sync.RouteFrame(src, outA, outB);
        Assert.InRange(outA[0], 0.19f, 0.21f);
        Assert.Equal(0f, outB[0]);
        Assert.True(t2.FramesDeliveredA > t1.FramesDeliveredA);
    }

    [Fact]
    public void X04_AvSyncCalibrator_ComputesMedianAndGeneratesPlayerHint()
    {
        var cal = new AvSyncCalibrator();
        cal.RecordTrialTap(160);
        cal.RecordTrialTap(185);
        cal.RecordTrialTap(175);
        cal.RecordTrialTap(420); // outlier tap
        cal.RecordTrialTap(170);

        var res = cal.FinalizeCalibration("PAIR1", "A2DP Stereo");
        Assert.NotNull(res);
        Assert.Equal(175, res!.RecommendedOffsetMs);
        Assert.Contains("-175 ms", res.PlayerHint);
        Assert.Equal(175, cal.GetSavedOffsetMs("PAIR1", "A2DP Stereo"));
    }

    [Fact]
    public void X05_WorkplaceHandoff_AuthenticatesIntentAndRefusesInterruptingActiveCall()
    {
        byte[] secret = "aeris-local-shared-secret-32byte"u8.ToArray();
        var now = DateTimeOffset.UtcNow;
        var intent = WorkplaceHandoffService.CreateSignedIntent("Workstation-A", "AirPods Pro", "released-for-handoff", secret, now);

        Assert.True(WorkplaceHandoffService.EvaluateIncomingIntent(intent, secret, isCallActive: false, now.AddSeconds(2)).Allowed);
        Assert.False(WorkplaceHandoffService.EvaluateIncomingIntent(intent, secret, isCallActive: true, now.AddSeconds(2)).Allowed);
        Assert.False(WorkplaceHandoffService.EvaluateIncomingIntent(intent, secret, isCallActive: false, now.AddSeconds(45)).Allowed);
        Assert.False(WorkplaceHandoffService.EvaluateIncomingIntent(intent, "wrong-secret"u8.ToArray(), isCallActive: false, now.AddSeconds(2)).Allowed);
    }
}

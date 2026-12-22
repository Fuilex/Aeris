using System.Buffers.Binary;
using Aeris.Audio;
using Aeris.Core.Models;
using Xunit;

namespace Aeris.Core.Tests;

public sealed class Stage4Tests
{
    [Fact]
    public void W11_AapMicProtocol_BuildsExactStartStopAndParses0x58AccessUnits()
    {
        byte[] start = AapMicProtocol.BuildStartMicrophone();
        byte[] stop = AapMicProtocol.BuildStopMicrophone();

        Assert.Equal(19, start.Length);
        Assert.Equal(0x58, start[4]);
        Assert.Equal(0x96, start[17]);

        Assert.Equal(12, stop.Length);
        Assert.Equal(0x58, stop[4]);
        Assert.Equal(0x03, stop[10]);

        // Build synthetic 0x58 audio frame with 2 AUs (22-byte header + two records)
        byte[] pkt = new byte[22 + 5 + 4 + 5 + 3];
        pkt[0] = 0x04; pkt[2] = 0x04; pkt[4] = 0x58; pkt[6] = 0x01;
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(22, 4), 1000u);
        pkt[26] = 4;
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(31, 4), 1180u);
        pkt[35] = 3;

        Span<AapMicAccessUnit> aus = stackalloc AapMicAccessUnit[4];
        int count = AapMicProtocol.ParseAccessUnits(pkt, aus);
        Assert.Equal(2, count);
        Assert.Equal(1000u, aus[0].Timestamp24kHz);
        Assert.Equal(27, aus[0].Offset);
        Assert.Equal(4, aus[0].Length);
        Assert.Equal(1180u, aus[1].Timestamp24kHz);
        Assert.Equal(36, aus[1].Offset);
        Assert.Equal(3, aus[1].Length);
    }

    [Fact]
    public void W11_AapMicProtocol_Parses0x0EAudioStateReport()
    {
        byte[] pkt = [0x04, 0x00, 0x04, 0x00, 0x0E, 0x00, 1, 2, 3, 4, 5, 6, 0x21];
        Assert.True(AapMicProtocol.TryParseAudioState(pkt, out var report));
        Assert.True(report.CallAudioBit);
        Assert.True(report.MicStreamingBit);
    }

    [Fact]
    public void W11_AdaptiveJitterBuffer_ConcealsGapsAndTrimsOverflowWithoutNaN()
    {
        var jb = new AdaptiveJitterBuffer(initialDelayMs: 20, minDelayMs: 10, maxDelayMs: 60);
        short[] frame = new short[480]; // 10 ms @ 48 kHz
        for (int i = 0; i < frame.Length; i++)
            frame[i] = (short)(Math.Sin(2 * Math.PI * 440.0 * i / 48000.0) * 12000);

        // Prime 3 frames (30 ms)
        jb.Push(frame, 0);
        jb.Push(frame, 480);
        jb.Push(frame, 960);

        // Pull 1 frame cleanly
        short[] outBuf = new short[480];
        jb.PullInt16(outBuf);
        Assert.Contains(outBuf, s => Math.Abs(s) > 1000);

        // Inject a 480-sample clock gap (missing frame)
        jb.Push(frame, 1920);
        var statsAfterGap = jb.GetStats();
        Assert.True(statsAfterGap.Dropouts >= 1);
        Assert.True(statsAfterGap.ConcealedSamples >= 480);

        // Burst push past max delay -> must trim backlog
        for (int k = 0; k < 10; k++)
            jb.Push(frame, 2400 + k * 480);
        var statsAfterBurst = jb.GetStats();
        Assert.True(statsAfterBurst.TrimmedSamples > 0);
    }

    [Fact]
    public void W11_StereoTestSignal_VerifiesLeftRightSeparationAndEqualAmplitude()
    {
        float[] stereo = StereoTestSignalGenerator.GenerateInterleavedStereo(sampleRate: 48000, durationSeconds: 0.25, amplitude: 0.4f);
        var analysis = StereoTestSignalGenerator.AnalyzeInterleavedStereo(stereo, sampleRate: 48000);

        Assert.True(analysis.ChannelsDistinctAndBalanced);
        Assert.InRange(analysis.LeftRms, 0.25, 0.32);
        Assert.InRange(analysis.RightRms, 0.25, 0.32);
        Assert.InRange(analysis.LeftDominantHz, 420.0, 460.0);
        Assert.InRange(analysis.RightDominantHz, 640.0, 680.0);
    }

    [Fact]
    public void W13_W14_VoiceDspChain_RawIsBitExactAndProcessingMeetsRealTimeBudget()
    {
        var dsp = new VoiceDspChain(AerisMicMode.Raw);
        float[] original = new float[VoiceDspChain.FrameSamples];
        float[] working = new float[VoiceDspChain.FrameSamples];
        for (int i = 0; i < original.Length; i++)
            original[i] = 0.25f * MathF.Sin(2f * MathF.PI * 600f * i / VoiceDspChain.SampleRate);
        Array.Copy(original, working, original.Length);

        dsp.ProcessFrame(working);
        Assert.Equal(original, working);

        // Atomic swap to VoiceIsolation and run 100 frames (1 second of audio)
        dsp.SwapConfiguration(AerisMicMode.VoiceIsolation, new VoiceEnhancementSettings
        {
            HighPassFilter = true,
            BackgroundSuppression = true,
            AutoLevelAgc = true,
            PeakLimiter = true,
            SuppressionStrength = 0.8f
        });

        for (int f = 0; f < 100; f++)
        {
            for (int i = 0; i < working.Length; i++)
                working[i] = 0.25f * MathF.Sin(2f * MathF.PI * 500f * i / VoiceDspChain.SampleRate);
            dsp.ProcessFrame(working);
        }

        var metrics = dsp.GetMetrics();
        Assert.Equal(101, metrics.FramesProcessed);
        Assert.Equal(0, metrics.LateFrames);
        Assert.True(metrics.P95Microseconds < 5000.0, $"Expected p95 < 5000 us, got {metrics.P95Microseconds}");
    }

    [Fact]
    public void W13_W14_VoiceDspChain_HpfAttenuates30HzRumbleAndSoftLimiterPreventsClipping()
    {
        var dsp = new VoiceDspChain(AerisMicMode.Standard, new VoiceEnhancementSettings
        {
            HighPassFilter = true,
            BackgroundSuppression = false,
            AutoLevelAgc = false,
            PeakLimiter = true
        });

        float[] rumble = new float[VoiceDspChain.FrameSamples];
        float rmsAfter = 0;
        for (int f = 0; f < 12; f++)
        {
            for (int i = 0; i < rumble.Length; i++)
                rumble[i] = 0.5f * MathF.Sin(2f * MathF.PI * 25f * (f * rumble.Length + i) / VoiceDspChain.SampleRate);
            dsp.ProcessFrame(rumble);
            if (f == 11)
            {
                double sum = 0;
                for (int i = 0; i < rumble.Length; i++) sum += rumble[i] * rumble[i];
                rmsAfter = MathF.Sqrt((float)(sum / rumble.Length));
            }
        }
        // Input 25 Hz sine RMS is ~0.353; 85 Hz 2nd-order Butterworth must attenuate strongly
        Assert.True(rmsAfter < 0.08f, $"Expected strong rumble attenuation, got RMS={rmsAfter}");

        // Hot clipped signal must be soft-limited <= 0.90
        float[] hot = new float[VoiceDspChain.FrameSamples];
        Array.Fill(hot, 2.5f);
        VoiceDspChain.ApplySoftLimiter(hot, ceiling: 0.89f);
        Assert.All(hot, s => Assert.True(!float.IsNaN(s) && MathF.Abs(s) <= 0.90f));
    }

    [Fact]
    public void W13_MicProcessorCatalog_ListsBuiltInAndOptionalProcessors()
    {
        var all = MicProcessorCatalog.GetAll(optionalModelsDirectory: null);
        Assert.True(all.Count >= 4);
        Assert.Equal(4, all.Count(p => p.IsBuiltIn && p.IsInstalled));
        Assert.All(all.Where(p => !p.IsBuiltIn), p => Assert.False(p.IsInstalled));
    }

    [Fact]
    public void W16_AapMicProtocol_Upsample8kTo48kProducesExpectedLength()
    {
        short[] pcm8k = [0, 600, 1200, 600, 0];
        short[] pcm48k = new short[pcm8k.Length * 6];
        int n = AapMicProtocol.Upsample8kTo48k(pcm8k, pcm48k);
        Assert.Equal(30, n);
        Assert.Equal(0, pcm48k[0]);
        Assert.Equal(300, pcm48k[3]); // midpoint interpolation between 0 and 600
        Assert.Equal(600, pcm48k[6]);
    }

    [Fact]
    public void W17_AudioMixerEngine_BlocksFeedbackLoopAndHonorsSoloMuteAndDisconnect()
    {
        var mixer = new AudioMixerEngine { MasterEnabled = true };
        mixer.SetTargetRenderDevice("AIRPODS_OUT_ID");

        // Attempting to enable the target AirPods output as a loopback source MUST be blocked
        bool okLoop = mixer.TryUpsertSource(new MixerSourceConfig
        {
            DeviceId = "AIRPODS_OUT_ID",
            DisplayName = "AirPods Pro",
            IsOutputLoopback = true,
            Enabled = true,
            Gain01 = 0.5f
        }, out string? reason);
        Assert.False(okLoop);
        Assert.Equal("feedback-loop-blocked", reason);
        Assert.True(mixer.GetTelemetry().LoopGuardTriggered);

        // Two safe external sources
        Assert.True(mixer.TryUpsertSource(new MixerSourceConfig
        {
            DeviceId = "MIC_1",
            DisplayName = "USB Mic",
            Enabled = true,
            Gain01 = 0.5f
        }, out _));
        Assert.True(mixer.TryUpsertSource(new MixerSourceConfig
        {
            DeviceId = "LINE_IN",
            DisplayName = "Line In",
            Enabled = true,
            Gain01 = 0.5f,
            Solo = true
        }, out _));

        float[] a = [0.4f, 0.4f, 0.4f, 0.4f];
        float[] b = [0.2f, 0.2f, 0.2f, 0.2f];
        float[] mixed = new float[4];

        // Solo on LINE_IN -> only LINE_IN (0.2 * 0.5 = 0.1) appears
        mixer.MixFrame([("MIC_1", a), ("LINE_IN", b)], mixed);
        Assert.InRange(mixed[0], 0.09f, 0.11f);

        // Mark LINE_IN disconnected -> preserves entry without deleting or substituting
        mixer.MarkSourceDisconnected("LINE_IN");
        var src = mixer.GetSources().Single(s => s.DeviceId == "LINE_IN");
        Assert.False(src.IsConnected);
        Assert.True(src.Enabled);
    }

    [Fact]
    public void W15_PairProfileDefaults_KeepLowLatencyAndExperimentalOptionsOff()
    {
        var defaults = new PairProfileSettings();
        Assert.False(defaults.LowAudioLatencyEnabled);
        Assert.False(defaults.LowMicLatencyEnabled);
        Assert.False(defaults.HdVoiceExperimentalEnabled);
        Assert.False(defaults.VirtualMicExperimentalOptIn);
        Assert.False(defaults.AudioMixerEnabled);
    }
}

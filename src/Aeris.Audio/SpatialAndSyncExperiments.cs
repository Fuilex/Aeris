using System.Diagnostics;

namespace Aeris.Audio;

// ─────────────────────────── X02: Isolated Binaural Spatial Demo (Flag-Gated) ───────────────────────────

public readonly record struct SpatialDemoStats(
    double LastRenderMicroseconds,
    float RelativeYawDeg,
    bool IsNeutralFallback);

/// <summary>
/// Isolated local binaural ITD + ILD reference demo renderer (X02, OFF by default).
/// Renders ONLY a local reference sound source; explicitly NOT Apple Spatial Audio and does not hijack Windows system audio.
/// Gracefully returns to neutral stereo if orientation sensor data stops arriving.
/// </summary>
public sealed class SpatialDemoEngine
{
    public const int SampleRate = 48000;
    private const int MaxDelaySamples = 40; // ~0.83 ms > max human ITD (~0.65 ms)
    private readonly float[] _delayLine = new float[MaxDelaySamples + 1];
    private int _delayWrite;
    private float _centerYawDeg;
    private float _currentYawDeg;
    private long _lastSensorTickMs;
    private double _lastRenderUs;

    public bool IsEnabled { get; set; }

    public void Recenter(float currentYawDeg) => _centerYawDeg = currentYawDeg;

    public void UpdateHeadYaw(float yawDeg, long timestampMs)
    {
        _currentYawDeg = yawDeg;
        _lastSensorTickMs = timestampMs;
    }

    public SpatialDemoStats RenderMonoToBinauralStereo(
        ReadOnlySpan<float> monoInput,
        Span<float> interleavedStereoOut,
        long nowMs)
    {
        long t0 = Stopwatch.GetTimestamp();
        bool sensorFresh = _lastSensorTickMs > 0 && (nowMs - _lastSensorTickMs) <= 1500;
        bool neutral = !IsEnabled || !sensorFresh;
        float relYaw = neutral ? 0f : Math.Clamp(_currentYawDeg - _centerYawDeg, -90f, 90f);

        // Acoustic ITD + ILD approximation for azimuthal angle theta in [-90..+90] deg
        float rad = relYaw * (MathF.PI / 180f);
        float sinT = MathF.Sin(rad);
        float itdSamples = MathF.Abs(sinT) * 31f; // up to ~0.65 ms @ 48 kHz
        int delayInt = Math.Clamp((int)MathF.Round(itdSamples), 0, MaxDelaySamples - 1);

        // Head shadow attenuation on far ear (up to ~6 dB)
        float leftGain = sinT > 0 ? 1.0f : Math.Clamp(1.0f + sinT * 0.48f, 0.50f, 1.0f);
        float rightGain = sinT < 0 ? 1.0f : Math.Clamp(1.0f - sinT * 0.48f, 0.50f, 1.0f);
        bool delayRight = sinT > 0; // head turned right -> source is to the left -> right ear delayed

        int frames = Math.Min(monoInput.Length, interleavedStereoOut.Length / 2);
        for (int i = 0; i < frames; i++)
        {
            float x = monoInput[i];
            _delayLine[_delayWrite] = x;
            int readIdx = (_delayWrite - delayInt + _delayLine.Length) % _delayLine.Length;
            float delayed = _delayLine[readIdx];
            _delayWrite = (_delayWrite + 1) % _delayLine.Length;

            if (neutral)
            {
                interleavedStereoOut[i * 2] = x;
                interleavedStereoOut[i * 2 + 1] = x;
            }
            else
            {
                interleavedStereoOut[i * 2] = (delayRight ? x : delayed) * leftGain;
                interleavedStereoOut[i * 2 + 1] = (delayRight ? delayed : x) * rightGain;
            }
        }

        _lastRenderUs = (Stopwatch.GetTimestamp() - t0) * 1_000_000.0 / Stopwatch.Frequency;
        return new SpatialDemoStats(_lastRenderUs, relYaw, neutral);
    }
}

// ─────────────────────────── X03: Dual Output Local Sync Prototype (Flag-Gated) ───────────────────────────

public readonly record struct DualOutputTelemetry(
    bool OutputAConnected,
    bool OutputBConnected,
    bool SharedPaused,
    double EstimatedDriftMs,
    long FramesDeliveredA,
    long FramesDeliveredB);

/// <summary>
/// Experimental dual-output local sync stream engine (X03, OFF by default).
/// Feeds two independent local Windows outputs with independent gains, shared pause, clock-drift estimation,
/// and uninterrupted single-output survival when output B disconnects. Explicitly NOT Apple Audio Sharing.
/// </summary>
public sealed class DualOutputSyncEngine
{
    public bool OutputAConnected { get; set; } = true;
    public bool OutputBConnected { get; set; } = true;
    public float GainA { get; set; } = 0.8f;
    public float GainB { get; set; } = 0.8f;
    public bool SharedPaused { get; set; }

    private long _framesA;
    private long _framesB;
    private double _estimatedDriftMs;

    public void UpdateClockObservation(long playedFramesA, long playedFramesB, int sampleRate = 48000)
    {
        if (!OutputAConnected || !OutputBConnected || sampleRate <= 0)
        {
            _estimatedDriftMs = 0;
            return;
        }
        _estimatedDriftMs = (playedFramesA - playedFramesB) * 1000.0 / sampleRate;
    }

    public DualOutputTelemetry RouteFrame(ReadOnlySpan<float> source, Span<float> outA, Span<float> outB)
    {
        outA.Clear();
        outB.Clear();

        if (!SharedPaused)
        {
            int n = source.Length;
            if (OutputAConnected && outA.Length >= n)
            {
                float ga = Math.Clamp(GainA, 0f, 1.5f);
                for (int i = 0; i < n; i++) outA[i] = source[i] * ga;
                VoiceDspChain.ApplySoftLimiter(outA[..n]);
                _framesA += n;
            }
            if (OutputBConnected && outB.Length >= n)
            {
                float gb = Math.Clamp(GainB, 0f, 1.5f);
                for (int i = 0; i < n; i++) outB[i] = source[i] * gb;
                VoiceDspChain.ApplySoftLimiter(outB[..n]);
                _framesB += n;
            }
        }

        return new DualOutputTelemetry(OutputAConnected, OutputBConnected, SharedPaused, _estimatedDriftMs, _framesA, _framesB);
    }
}

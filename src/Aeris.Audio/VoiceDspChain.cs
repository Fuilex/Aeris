using System.Diagnostics;

namespace Aeris.Audio;

public enum AerisMicMode
{
    Raw = 0,
    Standard = 1,
    VoiceIsolation = 2,
    WideSpectrum = 3
}

public sealed record MicProcessorDescriptor(
    string Id,
    string DisplayName,
    AerisMicMode Mode,
    bool IsBuiltIn,
    bool IsInstalled,
    double EstimatedLatencyMs,
    double EstimatedDownloadMb,
    string EngineKind,
    string License);

public sealed record VoiceEnhancementSettings
{
    public bool HighPassFilter { get; init; } = true;
    public bool BackgroundSuppression { get; init; } = true;
    public bool AutoLevelAgc { get; init; } = true;
    public bool PeakLimiter { get; init; } = true;
    public bool FullRangePresence { get; init; } = false;
    public float SuppressionStrength { get; init; } = 0.65f; // 0..1
}

public readonly record struct DspTimingMetrics(
    long FramesProcessed,
    long LateFrames,
    double P50Microseconds,
    double P95Microseconds,
    double MaxMicroseconds,
    float InputPeakDbfs,
    float OutputPeakDbfs);

/// <summary>
/// Pluggable voice processing catalog (W13).
/// Ships zero-dependency built-in real-time DSP engines for every category (Raw, Standard, Voice Isolation, Wide Spectrum)
/// and describes optional external ONNX/WebRTC packs honestly without bundling unverified neural weights.
/// </summary>
public static class MicProcessorCatalog
{
    public static IReadOnlyList<MicProcessorDescriptor> GetAll(string? optionalModelsDirectory = null)
    {
        bool HasModel(string fileName) =>
            !string.IsNullOrWhiteSpace(optionalModelsDirectory) &&
            File.Exists(Path.Combine(optionalModelsDirectory, fileName));

        return
        [
            new("raw", "Raw (No Processing)", AerisMicMode.Raw, true, true, 0.0, 0.0, "Pass-through", "GPL-3.0"),
            new("aeris-dsp-standard", "Aeris DSP Standard (48 kHz)", AerisMicMode.Standard, true, true, 1.0, 0.0, "Built-in DSP", "GPL-3.0"),
            new("aeris-dsp-isolation", "Aeris DSP Voice Isolation (48 kHz)", AerisMicMode.VoiceIsolation, true, true, 2.0, 0.0, "Built-in DSP", "GPL-3.0"),
            new("aeris-dsp-wide", "Aeris DSP Wide Spectrum (48 kHz)", AerisMicMode.WideSpectrum, true, true, 1.0, 0.0, "Built-in DSP", "GPL-3.0"),
            new("onnx-gtcrn", "GTCRN 16k + HB (Optional ONNX)", AerisMicMode.Standard, false, HasModel("gtcrn.onnx"), 16.0, 0.4, "ONNX Runtime", "MIT"),
            new("onnx-dpdfnet8", "DPDFNet-8 48k (Optional ONNX)", AerisMicMode.VoiceIsolation, false, HasModel("dpdfnet8.onnx"), 20.0, 12.5, "ONNX Runtime", "MIT"),
            new("onnx-nsnet2", "NSNet2 48k (Optional ONNX)", AerisMicMode.VoiceIsolation, false, HasModel("nsnet2.onnx"), 20.0, 10.8, "ONNX Runtime", "CC-BY-4.0 / MIT"),
            new("onnx-fastenhancer", "FastEnhancer-S 48k (Optional ONNX)", AerisMicMode.VoiceIsolation, false, HasModel("fastenhancer_s.onnx"), 12.0, 4.2, "ONNX Runtime", "MIT"),
            new("onnx-dfn3", "DeepFilterNet3 48k (Optional ONNX)", AerisMicMode.VoiceIsolation, false, HasModel("deepfilternet3.onnx"), 20.0, 9.6, "ONNX Runtime", "MIT / Apache-2.0"),
            new("dsp-webrtc", "WebRTC HPF + NS (Optional Native)", AerisMicMode.WideSpectrum, false, HasModel("webrtc_ns.dll"), 10.0, 1.2, "Native DSP", "BSD-3-Clause"),
        ];
    }
}

/// <summary>
/// Real-time, zero-allocation-per-frame voice DSP processor at 48 kHz mono (W13 + W14).
/// Supports lock-free configuration swaps on frame boundaries, independent HPF / adaptive noise suppression /
/// AGC / presence / soft peak limiter stages, and live p50/p95 block timing instrumentation.
/// </summary>
public sealed class VoiceDspChain
{
    public const int SampleRate = 48000;
    public const int FrameSamples = 480; // 10 ms @ 48 kHz
    private const double FrameBudgetUs = 10_000.0;

    private sealed class ChainConfig
    {
        public AerisMicMode Mode { get; init; }
        public VoiceEnhancementSettings Enhance { get; init; } = new();
    }

    private volatile ChainConfig _activeConfig;

    // 2nd-order Butterworth HPF biquad state (85 Hz for Standard/Isolation, 55 Hz for Wide Spectrum)
    private float _hpfX1, _hpfX2, _hpfY1, _hpfY2;
    // Presence gentle high-shelf (~3 kHz) state
    private float _presZ1;
    // Adaptive noise floor & smoothed gate gain
    private float _noiseFloorRms = 0.004f;
    private float _gateGain = 1.0f;
    // AGC envelope
    private float _agcGain = 1.0f;

    // Fixed ring for p50 / p95 microsecond timing (zero allocations in ProcessFrame!)
    private readonly double[] _timingRing = new double[128];
    private readonly double[] _timingSortScratch = new double[128];
    private int _timingIndex;
    private int _timingCount;
    private long _framesProcessed;
    private long _lateFrames;
    private double _maxUs;
    private float _lastInPeak;
    private float _lastOutPeak;

    public VoiceDspChain(AerisMicMode initialMode = AerisMicMode.Standard, VoiceEnhancementSettings? enhance = null)
    {
        _activeConfig = new ChainConfig
        {
            Mode = initialMode,
            Enhance = enhance ?? new VoiceEnhancementSettings()
        };
    }

    public AerisMicMode Mode => _activeConfig.Mode;
    public VoiceEnhancementSettings Enhancement => _activeConfig.Enhance;

    /// <summary>
    /// Prepares new settings off the real-time thread and swaps atomically on the next frame boundary (W14).
    /// Never restarts Bluetooth or locks the audio callback.
    /// </summary>
    public void SwapConfiguration(AerisMicMode mode, VoiceEnhancementSettings enhance)
    {
        _activeConfig = new ChainConfig
        {
            Mode = mode,
            Enhance = enhance with { SuppressionStrength = Math.Clamp(enhance.SuppressionStrength, 0f, 1f) }
        };
    }

    public void ResetState()
    {
        _hpfX1 = _hpfX2 = _hpfY1 = _hpfY2 = 0f;
        _presZ1 = 0f;
        _noiseFloorRms = 0.004f;
        _gateGain = 1.0f;
        _agcGain = 1.0f;
    }

    /// <summary>
    /// Processes one audio frame in-place (float [-1.0 .. +1.0]). Strictly zero allocations, zero I/O, zero UI calls.
    /// </summary>
    public void ProcessFrame(Span<float> frame)
    {
        if (frame.IsEmpty) return;

        long t0 = Stopwatch.GetTimestamp();
        ChainConfig cfg = _activeConfig;

        float inPeak = 0f;
        for (int i = 0; i < frame.Length; i++)
        {
            float a = MathF.Abs(frame[i]);
            if (a > inPeak) inPeak = a;
        }
        _lastInPeak = inPeak;

        if (cfg.Mode != AerisMicMode.Raw)
        {
            // 1. High-Pass Filter (rumble & handling hum removal)
            if (cfg.Enhance.HighPassFilter)
            {
                float fc = cfg.Mode == AerisMicMode.WideSpectrum ? 55f
                    : cfg.Mode == AerisMicMode.VoiceIsolation ? 110f
                    : 85f;
                ApplyButterworthHpf(frame, fc);
            }

            // 2. Adaptive noise floor suppression (mode-tuned Wiener-like smooth gain)
            if (cfg.Enhance.BackgroundSuppression)
            {
                float strength = cfg.Mode switch
                {
                    AerisMicMode.VoiceIsolation => Math.Clamp(cfg.Enhance.SuppressionStrength * 1.25f, 0.35f, 0.95f),
                    AerisMicMode.WideSpectrum => Math.Clamp(cfg.Enhance.SuppressionStrength * 0.35f, 0.05f, 0.45f),
                    _ => Math.Clamp(cfg.Enhance.SuppressionStrength, 0.15f, 0.80f)
                };
                ApplyAdaptiveNoiseSuppression(frame, strength);
            }

            // 3. Auto-Level AGC (smooth RMS leveling without pumping)
            if (cfg.Enhance.AutoLevelAgc)
            {
                ApplySmoothAgc(frame, targetRms: 0.11f, maxGain: 6.0f, minGain: 0.45f);
            }

            // 4. Natural full-range presence tilt (subtle clarity boost around speech harmonics)
            if (cfg.Enhance.FullRangePresence || cfg.Mode == AerisMicMode.WideSpectrum)
            {
                ApplyGentlePresence(frame, amount: 0.16f);
            }

            // 5. Soft Peak Limiter (tanh knee at -1 dBFS, prevents hard clipping)
            if (cfg.Enhance.PeakLimiter)
            {
                ApplySoftLimiter(frame, ceiling: 0.89f);
            }
        }

        float outPeak = 0f;
        for (int i = 0; i < frame.Length; i++)
        {
            float a = MathF.Abs(frame[i]);
            if (a > outPeak) outPeak = a;
        }
        _lastOutPeak = outPeak;

        long elapsedTicks = Stopwatch.GetTimestamp() - t0;
        double us = elapsedTicks * 1_000_000.0 / Stopwatch.Frequency;
        _timingRing[_timingIndex] = us;
        _timingIndex = (_timingIndex + 1) % _timingRing.Length;
        if (_timingCount < _timingRing.Length) _timingCount++;
        _framesProcessed++;
        if (us > FrameBudgetUs) _lateFrames++;
        if (us > _maxUs) _maxUs = us;
    }

    public static void Int16ToFloat(ReadOnlySpan<short> src, Span<float> dst)
    {
        int n = Math.Min(src.Length, dst.Length);
        const float inv = 1f / 32768f;
        for (int i = 0; i < n; i++)
            dst[i] = src[i] * inv;
    }

    public static void FloatToInt16(ReadOnlySpan<float> src, Span<short> dst)
    {
        int n = Math.Min(src.Length, dst.Length);
        for (int i = 0; i < n; i++)
            dst[i] = (short)Math.Clamp(MathF.Round(src[i] * 32767f), -32768f, 32767f);
    }

    public DspTimingMetrics GetMetrics()
    {
        int count = _timingCount;
        double p50 = 0, p95 = 0;
        if (count > 0)
        {
            Array.Copy(_timingRing, _timingSortScratch, count);
            Array.Sort(_timingSortScratch, 0, count);
            p50 = _timingSortScratch[count / 2];
            p95 = _timingSortScratch[Math.Min(count - 1, (int)(count * 0.95))];
        }
        return new DspTimingMetrics(
            _framesProcessed,
            _lateFrames,
            p50,
            p95,
            _maxUs,
            LinearToDbfs(_lastInPeak),
            LinearToDbfs(_lastOutPeak));
    }

    private void ApplyButterworthHpf(Span<float> x, float cutoffHz)
    {
        float w0 = 2f * MathF.PI * cutoffHz / SampleRate;
        float cosW0 = MathF.Cos(w0);
        float alpha = MathF.Sin(w0) / MathF.Sqrt(2f);
        float a0 = 1f + alpha;
        float b0 = ((1f + cosW0) * 0.5f) / a0;
        float b1 = -(1f + cosW0) / a0;
        float b2 = b0;
        float a1 = (-2f * cosW0) / a0;
        float a2 = (1f - alpha) / a0;

        float x1 = _hpfX1, x2 = _hpfX2, y1 = _hpfY1, y2 = _hpfY2;
        for (int i = 0; i < x.Length; i++)
        {
            float xi = x[i];
            float yi = b0 * xi + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
            x2 = x1; x1 = xi;
            y2 = y1; y1 = yi;
            x[i] = yi;
        }
        _hpfX1 = x1; _hpfX2 = x2; _hpfY1 = y1; _hpfY2 = y2;
    }

    private void ApplyAdaptiveNoiseSuppression(Span<float> x, float strength)
    {
        double sumSq = 0;
        for (int i = 0; i < x.Length; i++)
            sumSq += x[i] * x[i];
        float rms = MathF.Sqrt((float)(sumSq / x.Length));

        // Track background noise floor slowly upward when quiet, faster downward
        if (rms < _noiseFloorRms)
            _noiseFloorRms = _noiseFloorRms * 0.85f + rms * 0.15f;
        else if (rms < _noiseFloorRms * 2.2f)
            _noiseFloorRms = _noiseFloorRms * 0.985f + rms * 0.015f;
        _noiseFloorRms = Math.Clamp(_noiseFloorRms, 0.0004f, 0.06f);

        // Wiener-inspired SNR gain: SNR = rms^2 / noise^2
        float snr = (rms * rms) / (_noiseFloorRms * _noiseFloorRms + 1e-9f);
        float floorGain = Math.Clamp(1f - strength * 0.92f, 0.06f, 1f);
        float targetGain = snr <= 1.3f
            ? floorGain
            : Math.Clamp((snr - 1f) / (snr + strength * 2.5f), floorGain, 1f);

        float alpha = targetGain > _gateGain ? 0.35f : 0.08f; // fast attack on speech, smooth release
        float g = _gateGain;
        for (int i = 0; i < x.Length; i++)
        {
            g += (targetGain - g) * alpha * 0.05f;
            x[i] *= g;
        }
        _gateGain = g;
    }

    private void ApplySmoothAgc(Span<float> x, float targetRms, float maxGain, float minGain)
    {
        double sumSq = 0;
        for (int i = 0; i < x.Length; i++)
            sumSq += x[i] * x[i];
        float rms = MathF.Sqrt((float)(sumSq / x.Length));

        // Only adjust gain when speech is present above noise floor
        if (rms > _noiseFloorRms * 2.2f && rms > 0.003f)
        {
            float desired = Math.Clamp(targetRms / rms, minGain, maxGain);
            float coeff = desired < _agcGain ? 0.18f : 0.03f; // fast attenuation on loud peaks, slow gentle lift
            _agcGain += (desired - _agcGain) * coeff;
        }

        float gain = _agcGain;
        for (int i = 0; i < x.Length; i++)
            x[i] *= gain;
    }

    private void ApplyGentlePresence(Span<float> x, float amount)
    {
        float z1 = _presZ1;
        for (int i = 0; i < x.Length; i++)
        {
            float xi = x[i];
            float hp = xi - z1;
            z1 = xi * 0.72f + z1 * 0.28f;
            x[i] = xi + hp * amount;
        }
        _presZ1 = z1;
    }

    public static void ApplySoftLimiter(Span<float> x, float ceiling = 0.89f)
    {
        float invCeil = 1f / Math.Max(0.1f, ceiling);
        for (int i = 0; i < x.Length; i++)
        {
            float s = x[i];
            if (MathF.Abs(s) > ceiling * 0.75f)
            {
                x[i] = ceiling * MathF.Tanh(s * invCeil);
            }
        }
    }

    private static float LinearToDbfs(float peak) =>
        peak <= 1e-6f ? -120f : 20f * MathF.Log10(peak);
}

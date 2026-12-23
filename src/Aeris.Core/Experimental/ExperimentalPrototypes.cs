namespace Aeris.Core.Experimental;

// ─────────────────────────── X01: Head Gesture Detector (Flag-Gated) ───────────────────────────

public enum HeadGestureKind
{
    None = 0,
    NodAccept = 1,
    ShakeDismiss = 2
}

public readonly record struct ImuHeadSample(long TimestampMs, float PitchDeg, float YawDeg);

public readonly record struct HeadGestureDetection(HeadGestureKind Kind, float Confidence01, long TimestampMs);

/// <summary>
/// Experimental IMU head gesture detector (X01, OFF by default).
/// Uses ONLY headset IMU pitch/yaw samples (zero webcam, zero mouse cursor hijacking),
/// supports neutral calibration, confidence thresholding, and anti-chatter cooldown for Aeris notifications.
/// </summary>
public sealed class HeadGestureDetector
{
    private readonly List<ImuHeadSample> _window = [];
    private float _neutralPitch;
    private float _neutralYaw;
    private long _cooldownUntilMs;

    public bool IsEnabled { get; set; }
    public float MinConfidence { get; set; } = 0.65f;
    public int CooldownMs { get; set; } = 1500;

    public void CalibrateNeutral(float pitchDeg, float yawDeg)
    {
        _neutralPitch = pitchDeg;
        _neutralYaw = yawDeg;
        _window.Clear();
    }

    public HeadGestureDetection? Feed(ImuHeadSample sample)
    {
        if (!IsEnabled) return null;

        _window.Add(sample);
        long cutoff = sample.TimestampMs - 900;
        _window.RemoveAll(s => s.TimestampMs < cutoff);

        if (sample.TimestampMs < _cooldownUntilMs || _window.Count < 4)
            return null;

        float minPitch = float.MaxValue, maxPitch = float.MinValue;
        float minYaw = float.MaxValue, maxYaw = float.MinValue;
        foreach (var s in _window)
        {
            float p = s.PitchDeg - _neutralPitch;
            float y = s.YawDeg - _neutralYaw;
            if (p < minPitch) minPitch = p;
            if (p > maxPitch) maxPitch = p;
            if (y < minYaw) minYaw = y;
            if (y > maxYaw) maxYaw = y;
        }

        float pitchSpan = maxPitch - minPitch;
        float yawSpan = maxYaw - minYaw;

        // Distinct Nod (pitch dominant, yaw quiet) vs Shake (yaw dominant, pitch quiet)
        if (pitchSpan >= 18f && yawSpan < pitchSpan * 0.45f)
        {
            float conf = Math.Clamp(pitchSpan / 32f, 0f, 1f);
            if (conf >= MinConfidence)
            {
                _cooldownUntilMs = sample.TimestampMs + CooldownMs;
                _window.Clear();
                return new HeadGestureDetection(HeadGestureKind.NodAccept, conf, sample.TimestampMs);
            }
        }
        else if (yawSpan >= 24f && pitchSpan < yawSpan * 0.45f)
        {
            float conf = Math.Clamp(yawSpan / 40f, 0f, 1f);
            if (conf >= MinConfidence)
            {
                _cooldownUntilMs = sample.TimestampMs + CooldownMs;
                _window.Clear();
                return new HeadGestureDetection(HeadGestureKind.ShakeDismiss, conf, sample.TimestampMs);
            }
        }

        return null;
    }
}

// ─────────────────────────── X04: Audio/Video Sync Calibrator (Flag-Gated) ───────────────────────────

public sealed record AvSyncCalibrationResult(
    string PairKey,
    string OutputPath,
    int RecommendedOffsetMs,
    int SampleCount,
    string PlayerHint);

/// <summary>
/// Experimental flash+click A/V sync calibrator (X04, OFF by default).
/// Computes trimmed median latency offset per pair &amp; audio path and formats numeric player hints
/// (e.g. VLC/mpv audio delay). Never claims negative latency or online game patching.
/// </summary>
public sealed class AvSyncCalibrator
{
    private readonly List<int> _trialsMs = [];
    private readonly Dictionary<string, int> _savedOffsetsMs = new(StringComparer.OrdinalIgnoreCase);

    public void ResetTrials() => _trialsMs.Clear();

    public void RecordTrialTap(int measuredOffsetMs)
    {
        if (measuredOffsetMs is >= -500 and <= 1500)
            _trialsMs.Add(measuredOffsetMs);
    }

    public AvSyncCalibrationResult? FinalizeCalibration(string pairKey, string outputPath)
    {
        if (_trialsMs.Count < 3) return null;
        var sorted = _trialsMs.OrderBy(x => x).ToList();
        int median = sorted[sorted.Count / 2];
        string key = $"{pairKey}|{outputPath}";
        _savedOffsetsMs[key] = median;
        return new AvSyncCalibrationResult(
            pairKey,
            outputPath,
            median,
            sorted.Count,
            $"Measured Bluetooth audio delay: ~{median} ms. Apply -{median} ms audio delay in mpv (--audio-delay=-{median / 1000.0:F3}) or VLC (J/K).");
    }

    public int? GetSavedOffsetMs(string pairKey, string outputPath) =>
        _savedOffsetsMs.TryGetValue($"{pairKey}|{outputPath}", out int val) ? val : null;
}

// ─────────────────────────── X05: Workplace Handoff Intent (Flag-Gated) ───────────────────────────

public sealed record WorkplaceHandoffIntent(
    int SchemaVersion,
    string SourceHostLabel,
    string DeviceAlias,
    string Action, // "released-for-handoff" | "request-release"
    DateTimeOffset IssuedAtUtc,
    string SignatureHex);

public sealed record WorkplaceHandoffDecision(
    bool Allowed,
    string Reason);

/// <summary>
/// Experimental workplace handoff coordinator (X05, OFF by default).
/// Coordinates explicit local "Release here / Connect there" intent using a shared user secret HMAC
/// without transmitting Bluetooth link keys, MAC addresses, or audio, and NEVER interrupts an active call
/// or simulates Apple iCloud handoff.
/// </summary>
public static class WorkplaceHandoffService
{
    public static WorkplaceHandoffIntent CreateSignedIntent(
        string sourceHostLabel,
        string deviceAlias,
        string action,
        byte[] sharedSecret,
        DateTimeOffset nowUtc)
    {
        string canonical = $"v1|{sourceHostLabel}|{deviceAlias}|{action}|{nowUtc.ToUnixTimeSeconds()}";
        byte[] sig = System.Security.Cryptography.HMACSHA256.HashData(sharedSecret, System.Text.Encoding.UTF8.GetBytes(canonical));
        return new WorkplaceHandoffIntent(1, sourceHostLabel, deviceAlias, action, nowUtc, Convert.ToHexString(sig));
    }

    public static WorkplaceHandoffDecision EvaluateIncomingIntent(
        WorkplaceHandoffIntent intent,
        byte[] sharedSecret,
        bool isCallActive,
        DateTimeOffset nowUtc)
    {
        if (Math.Abs((nowUtc - intent.IssuedAtUtc).TotalSeconds) > 30)
            return new WorkplaceHandoffDecision(false, "Handoff intent expired (> 30s).");

        string canonical = $"v1|{intent.SourceHostLabel}|{intent.DeviceAlias}|{intent.Action}|{intent.IssuedAtUtc.ToUnixTimeSeconds()}";
        byte[] expected = System.Security.Cryptography.HMACSHA256.HashData(sharedSecret, System.Text.Encoding.UTF8.GetBytes(canonical));
        byte[] provided;
        try { provided = Convert.FromHexString(intent.SignatureHex); }
        catch { return new WorkplaceHandoffDecision(false, "Malformed signature."); }

        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expected, provided))
            return new WorkplaceHandoffDecision(false, "Authentication signature mismatch.");

        if (isCallActive)
            return new WorkplaceHandoffDecision(false, "Handoff refused: active voice call in progress.");

        return new WorkplaceHandoffDecision(true, "Authenticated handoff intent accepted.");
    }
}

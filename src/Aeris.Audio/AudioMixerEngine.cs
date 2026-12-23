namespace Aeris.Audio;

public sealed record MixerSourceConfig
{
    public string DeviceId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool IsOutputLoopback { get; init; }
    public bool Enabled { get; init; }
    public float Gain01 { get; init; } = 0.15f; // Starts safely at low volume on first monitor enable (W17)!
    public bool Muted { get; init; }
    public bool Solo { get; init; }
    public bool IsConnected { get; init; } = true;
}

public readonly record struct MixerTelemetry(
    int ActiveSourceCount,
    long FramesMixed,
    long BufferDropouts,
    double EstimatedLatencyMs,
    bool LoopGuardTriggered);

/// <summary>
/// Real-time multi-source device audio mixer with feedback loop protection and soft peak limiter (W17).
/// Prevents mixing the target AirPods output device back into itself and preserves user picks across disconnects.
/// </summary>
public sealed class AudioMixerEngine
{
    private readonly object _gate = new();
    private readonly Dictionary<string, MixerSourceConfig> _sources = new(StringComparer.OrdinalIgnoreCase);
    private string? _targetRenderDeviceId;
    private bool _masterEnabled;
    private long _framesMixed;
    private long _dropouts;
    private bool _loopGuardTriggered;

    public bool MasterEnabled
    {
        get { lock (_gate) return _masterEnabled; }
        set { lock (_gate) _masterEnabled = value; }
    }

    public void SetTargetRenderDevice(string? targetDeviceId)
    {
        lock (_gate)
        {
            _targetRenderDeviceId = targetDeviceId;
            if (!string.IsNullOrWhiteSpace(targetDeviceId) &&
                _sources.TryGetValue(targetDeviceId, out var existing) &&
                existing.Enabled)
            {
                // Feedback loop protection: automatically disable monitoring of the target output itself!
                _sources[targetDeviceId] = existing with { Enabled = false };
                _loopGuardTriggered = true;
            }
        }
    }

    public bool TryUpsertSource(MixerSourceConfig config, out string? blockReason)
    {
        blockReason = null;
        if (string.IsNullOrWhiteSpace(config.DeviceId))
        {
            blockReason = "invalid-device-id";
            return false;
        }

        lock (_gate)
        {
            if (config.Enabled &&
                !string.IsNullOrWhiteSpace(_targetRenderDeviceId) &&
                string.Equals(config.DeviceId, _targetRenderDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                _loopGuardTriggered = true;
                blockReason = "feedback-loop-blocked";
                return false;
            }

            _sources[config.DeviceId] = config with
            {
                Gain01 = Math.Clamp(config.Gain01, 0f, 1.5f)
            };
            return true;
        }
    }

    /// <summary>Marks a source disconnected WITHOUT substituting a random other microphone (W17).</summary>
    public void MarkSourceDisconnected(string deviceId)
    {
        lock (_gate)
        {
            if (_sources.TryGetValue(deviceId, out var s))
                _sources[deviceId] = s with { IsConnected = false };
        }
    }

    public IReadOnlyList<MixerSourceConfig> GetSources()
    {
        lock (_gate) return _sources.Values.ToList();
    }

    public void RecordDropout() => Interlocked.Increment(ref _dropouts);

    /// <summary>
    /// Mixes enabled, unmuted (respecting Solo) source frames into <paramref name="output"/> with soft limiting.
    /// Zero allocations on the audio path.
    /// </summary>
    public void MixFrame(IReadOnlyList<(string DeviceId, float[] Samples)> inputs, Span<float> output)
    {
        output.Clear();
        if (output.IsEmpty) return;

        bool masterOn;
        bool anySolo = false;
        lock (_gate)
        {
            masterOn = _masterEnabled;
            if (!masterOn) return;
            foreach (var s in _sources.Values)
            {
                if (s.Enabled && s.IsConnected && s.Solo) { anySolo = true; break; }
            }
        }

        for (int k = 0; k < inputs.Count; k++)
        {
            var (devId, buf) = inputs[k];
            MixerSourceConfig? cfg;
            lock (_gate)
            {
                if (!_sources.TryGetValue(devId, out cfg)) continue;
                if (!string.IsNullOrWhiteSpace(_targetRenderDeviceId) &&
                    string.Equals(devId, _targetRenderDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    _loopGuardTriggered = true;
                    continue;
                }
            }

            if (!cfg.Enabled || !cfg.IsConnected || cfg.Muted) continue;
            if (anySolo && !cfg.Solo) continue;

            float g = cfg.Gain01;
            int n = Math.Min(output.Length, buf.Length);
            for (int i = 0; i < n; i++)
                output[i] += buf[i] * g;
        }

        VoiceDspChain.ApplySoftLimiter(output, ceiling: 0.90f);
        Interlocked.Increment(ref _framesMixed);
    }

    public MixerTelemetry GetTelemetry(double estimatedLatencyMs = 20.0)
    {
        lock (_gate)
        {
            int active = _sources.Values.Count(s => s.Enabled && s.IsConnected && !s.Muted);
            return new MixerTelemetry(
                active,
                Interlocked.Read(ref _framesMixed),
                Interlocked.Read(ref _dropouts),
                estimatedLatencyMs,
                _loopGuardTriggered);
        }
    }
}

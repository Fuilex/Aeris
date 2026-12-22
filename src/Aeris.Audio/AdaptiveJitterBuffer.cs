namespace Aeris.Audio;

public readonly record struct JitterBufferStats(
    long ReceivedSamples,
    long SentSamples,
    long ConcealedSamples,
    long Dropouts,
    long TrimmedSamples,
    int TargetDelayMs,
    double CurrentFillMs,
    double EstimatedDriftPpm);

/// <summary>
/// Lock-bounded, zero-allocation-per-frame adaptive jitter &amp; clock-drift buffer for 48 kHz mono PCM (W11).
/// Replaces native C++ jitter dependency so virtual mic &amp; voice pipelines operate reliably even when
/// optional native libraries are absent.
/// </summary>
public sealed class AdaptiveJitterBuffer
{
    public const int SampleRate = 48000;
    private const int CapacitySamples = SampleRate; // 1.0 s ring (power-safe linear wrap)

    private readonly object _gate = new();
    private readonly short[] _ring = new short[CapacitySamples];
    private readonly int _minDelaySamples;
    private readonly int _maxDelaySamples;

    private bool _primed;
    private long _writePos;
    private long _readPos;
    private long _lastExpectedInputClock = -1;
    private int _targetDelaySamples;
    private short _lastSample;
    private double _driftPpm;

    private long _received;
    private long _sent;
    private long _concealed;
    private long _dropouts;
    private long _trimmed;

    public AdaptiveJitterBuffer(int initialDelayMs = 45, int minDelayMs = 20, int maxDelayMs = 140)
    {
        _minDelaySamples = Math.Clamp(minDelayMs, 10, 100) * SampleRate / 1000;
        _maxDelaySamples = Math.Clamp(maxDelayMs, _minDelaySamples * 1000 / SampleRate + 20, 400) * SampleRate / 1000;
        _targetDelaySamples = Math.Clamp(initialDelayMs * SampleRate / 1000, _minDelaySamples, _maxDelaySamples);
    }

    public void Reset()
    {
        lock (_gate)
        {
            Array.Clear(_ring);
            _primed = false;
            _writePos = 0;
            _readPos = 0;
            _lastExpectedInputClock = -1;
            _lastSample = 0;
            _driftPpm = 0;
            _received = 0;
            _sent = 0;
            _concealed = 0;
            _dropouts = 0;
            _trimmed = 0;
        }
    }

    /// <summary>
    /// Pushes mono 48 kHz s16le samples timestamped at <paramref name="airPodsSampleClock"/>.
    /// Zero heap allocations. Automatically fills small missing gaps and trims late/overflow bursts.
    /// </summary>
    public void Push(ReadOnlySpan<short> pcm, long airPodsSampleClock)
    {
        if (pcm.IsEmpty) return;

        lock (_gate)
        {
            _received += pcm.Length;

            if (_lastExpectedInputClock >= 0)
            {
                long gap = airPodsSampleClock - _lastExpectedInputClock;
                if (gap > 0 && gap <= SampleRate / 4)
                {
                    // Missing AU(s) detected by clock jump: conceal with smooth decay into ring
                    for (long i = 0; i < gap; i++)
                    {
                        _lastSample = (short)(_lastSample * 0.92f);
                        _ring[_writePos % CapacitySamples] = _lastSample;
                        _writePos++;
                        _concealed++;
                    }
                    _dropouts++;
                }
                else if (gap < -SampleRate / 2 || gap > SampleRate / 4)
                {
                    // Major discontinuity (silence resumption or stream restart): re-sync cleanly
                    _readPos = Math.Max(0, _writePos - _targetDelaySamples);
                }
            }
            _lastExpectedInputClock = airPodsSampleClock + pcm.Length;

            for (int i = 0; i < pcm.Length; i++)
            {
                short s = pcm[i];
                _ring[_writePos % CapacitySamples] = s;
                _writePos++;
                _lastSample = s;
            }

            // Trim excess backlog if buffer grows past max delay (clock drift / burst protection)
            long buffered = _writePos - _readPos;
            if (buffered > _maxDelaySamples)
            {
                long trim = buffered - _targetDelaySamples;
                _readPos += trim;
                _trimmed += trim;
                _driftPpm = Math.Clamp(_driftPpm + 5.0, -500.0, 500.0);
            }

            if (!_primed && (_writePos - _readPos) >= _targetDelaySamples)
            {
                _primed = true;
            }
        }
    }

    /// <summary>
    /// Pulls <paramref name="output"/> samples at 48 kHz mono float [-32768..32767] (or normalized [-1..1] if scaled).
    /// Zero heap allocations. Conceals underruns with smooth fade-to-zero rather than hard clicks.
    /// </summary>
    public void PullInt16(Span<short> output)
    {
        if (output.IsEmpty) return;

        lock (_gate)
        {
            if (!_primed)
            {
                output.Clear();
                _concealed += output.Length;
                _sent += output.Length;
                return;
            }

            long available = _writePos - _readPos;
            if (available < output.Length)
            {
                int availInt = (int)Math.Max(0, available);
                for (int i = 0; i < availInt; i++)
                {
                    short s = _ring[_readPos % CapacitySamples];
                    output[i] = s;
                    _lastSample = s;
                    _readPos++;
                }
                for (int i = availInt; i < output.Length; i++)
                {
                    _lastSample = (short)(_lastSample * 0.90f);
                    output[i] = _lastSample;
                    _concealed++;
                }
                _dropouts++;
                _targetDelaySamples = Math.Min(_maxDelaySamples, _targetDelaySamples + (SampleRate / 200)); // +5 ms adaptive safety
                _driftPpm = Math.Clamp(_driftPpm - 5.0, -500.0, 500.0);
            }
            else
            {
                for (int i = 0; i < output.Length; i++)
                {
                    short s = _ring[_readPos % CapacitySamples];
                    output[i] = s;
                    _lastSample = s;
                    _readPos++;
                }
                // Slowly relax delay back toward nominal when healthy
                if (_targetDelaySamples > _minDelaySamples + (SampleRate / 100))
                    _targetDelaySamples -= 1;
            }

            _sent += output.Length;
        }
    }

    public JitterBufferStats GetStats()
    {
        lock (_gate)
        {
            long buffered = Math.Max(0, _writePos - _readPos);
            return new JitterBufferStats(
                _received,
                _sent,
                _concealed,
                _dropouts,
                _trimmed,
                _targetDelaySamples * 1000 / SampleRate,
                buffered * 1000.0 / SampleRate,
                _driftPpm);
        }
    }
}

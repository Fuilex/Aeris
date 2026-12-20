using System.Runtime.InteropServices;
using Aeris.Windows.Interop;

namespace Aeris.Windows.Services;

/// <summary>
/// Lightweight on-demand WASAPI loopback FFT spectrum analyzer (48 logarithmic frequency bars).
/// Only captures while explicitly started (when EqualizerView is open and visible), using zero
/// CPU when closed. Automatically targets the active AirPods render endpoint with fallback to
/// the default multimedia playback device.
/// </summary>
public sealed class AudioSpectrumService : IDisposable
{
    public const int BarCount = 48;

    private const int FftSize = 1024;
    private const int FftHalf = FftSize / 2;
    private const double MinFreqHz = 42.0;
    private const double MaxFreqHz = 14800.0;

    private readonly object _stateGate = new();
    private readonly float[] _publishedBars = new float[BarCount];
    private readonly float[] _hannWindow = new float[FftSize];

    private CancellationTokenSource? _cts;
    private Thread? _worker;
    private Guid _targetContainerId;
    private string? _targetFriendlyName;
    private bool _hasSignal;
    private bool _disposed;

    public AudioSpectrumService()
    {
        for (int i = 0; i < FftSize; i++)
        {
            _hannWindow[i] = 0.5f * (1.0f - MathF.Cos(2.0f * MathF.PI * i / (FftSize - 1)));
        }
    }

    public void UpdateTargetDevice(Guid containerId, string? friendlyName)
    {
        lock (_stateGate)
        {
            _targetContainerId = containerId;
            _targetFriendlyName = friendlyName;
        }
    }

    public void Start(Guid containerId, string? friendlyName)
    {
        lock (_stateGate)
        {
            if (_disposed) return;
            _targetContainerId = containerId;
            _targetFriendlyName = friendlyName;
            if (_worker is not null) return;

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _worker = new Thread(() => CaptureLoop(token))
            {
                IsBackground = true,
                Name = "Aeris.WasapiSpectrum",
                Priority = ThreadPriority.BelowNormal
            };
            _worker.SetApartmentState(ApartmentState.MTA);
            _worker.Start();
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Thread? worker;
        lock (_stateGate)
        {
            cts = _cts;
            worker = _worker;
            _cts = null;
            _worker = null;
            Array.Clear(_publishedBars);
            _hasSignal = false;
        }

        try { cts?.Cancel(); } catch { }
        try { worker?.Join(400); } catch { }
        try { cts?.Dispose(); } catch { }
    }

    public bool TryCopySpectrum(Span<float> destination, out bool hasSignal)
    {
        if (destination.Length < BarCount)
        {
            hasSignal = false;
            return false;
        }

        lock (_stateGate)
        {
            _publishedBars.AsSpan().CopyTo(destination);
            hasSignal = _hasSignal;
            return true;
        }
    }

    private void CaptureLoop(CancellationToken ct)
    {
        var ring = new float[FftSize];
        int ringPos = 0;
        var fftRe = new float[FftSize];
        var fftIm = new float[FftSize];
        var rawBars = new float[BarCount];
        var smoothBars = new float[BarCount];
        var spatialBars = new float[BarCount];
        float agcCeilingDb = -14.0f;

        while (!ct.IsCancellationRequested)
        {
            CoreAudioInterop.IMMDeviceEnumerator? enumerator = null;
            CoreAudioInterop.IMMDevice? device = null;
            CoreAudioInterop.IAudioClient? audioClient = null;
            CoreAudioInterop.IAudioCaptureClient? captureClient = null;
            IntPtr formatPtr = IntPtr.Zero;

            try
            {
                enumerator = (CoreAudioInterop.IMMDeviceEnumerator)new CoreAudioInterop.MMDeviceEnumeratorComObject();
                device = ResolveTargetEndpoint(enumerator);
                if (device is null)
                {
                    DecayPublishedToZero(smoothBars);
                    WaitBrief(ct, 400);
                    continue;
                }

                Guid iidClient = CoreAudioInterop.IID_IAudioClient;
                int hr = device.Activate(ref iidClient, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out object clientObj);
                if (hr != 0 || clientObj is not CoreAudioInterop.IAudioClient client)
                {
                    DecayPublishedToZero(smoothBars);
                    WaitBrief(ct, 500);
                    continue;
                }
                audioClient = client;

                hr = audioClient.GetMixFormat(out formatPtr);
                if (hr != 0 || formatPtr == IntPtr.Zero)
                {
                    DecayPublishedToZero(smoothBars);
                    WaitBrief(ct, 500);
                    continue;
                }

                var wfx = Marshal.PtrToStructure<CoreAudioInterop.WAVEFORMATEX>(formatPtr);
                bool isFloat = IsFloatFormat(wfx, formatPtr);
                int channels = Math.Max(1, (int)wfx.nChannels);
                int bitsPerSample = Math.Max(8, (int)wfx.wBitsPerSample);
                int sampleRate = Math.Max(8000, (int)wfx.nSamplesPerSec);

                // 60 ms shared-mode loopback buffer
                const long bufferDuration100Ns = 600_000;
                hr = audioClient.Initialize(
                    CoreAudioInterop.AUDCLNT_SHAREMODE_SHARED,
                    CoreAudioInterop.AUDCLNT_STREAMFLAGS_LOOPBACK,
                    bufferDuration100Ns,
                    0,
                    formatPtr,
                    IntPtr.Zero);

                if (hr != 0)
                {
                    DecayPublishedToZero(smoothBars);
                    WaitBrief(ct, 500);
                    continue;
                }

                Guid iidCapture = CoreAudioInterop.IID_IAudioCaptureClient;
                hr = audioClient.GetService(ref iidCapture, out object capObj);
                if (hr != 0 || capObj is not CoreAudioInterop.IAudioCaptureClient cap)
                {
                    DecayPublishedToZero(smoothBars);
                    WaitBrief(ct, 500);
                    continue;
                }
                captureClient = cap;

                hr = audioClient.Start();
                if (hr != 0)
                {
                    DecayPublishedToZero(smoothBars);
                    WaitBrief(ct, 500);
                    continue;
                }

                string? activeDeviceId = null;
                try { device.GetId(out activeDeviceId); } catch { }

                int idleTicks = 0;
                int endpointCheckCounter = 0;

                while (!ct.IsCancellationRequested)
                {
                    int packetHr = captureClient.GetNextPacketSize(out uint packetFrames);
                    if (packetHr < 0)
                        break; // Device invalidated or stream reset

                    bool gotAudioFrames = false;
                    bool gotExplicitSilence = false;
                    float peakSample = 0f;

                    while (packetFrames > 0 && !ct.IsCancellationRequested)
                    {
                        int bufHr = captureClient.GetBuffer(
                            out IntPtr dataPtr,
                            out uint numFrames,
                            out uint flags,
                            out _,
                            out _);

                        if (bufHr < 0)
                        {
                            packetHr = bufHr;
                            break;
                        }

                        try
                        {
                            bool isSilent = (flags & CoreAudioInterop.AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero;
                            if (isSilent)
                            {
                                gotExplicitSilence = true;
                                int count = (int)Math.Min(numFrames, (uint)FftSize);
                                for (int i = 0; i < count; i++)
                                {
                                    ring[ringPos] = 0f;
                                    ringPos = (ringPos + 1) & (FftSize - 1);
                                }
                            }
                            else
                            {
                                float localPeak = IngestFrames(dataPtr, (int)numFrames, channels, bitsPerSample, isFloat, ring, ref ringPos);
                                if (localPeak > peakSample) peakSample = localPeak;
                                if (localPeak > 0.00045f) gotAudioFrames = true;
                            }
                        }
                        finally
                        {
                            captureClient.ReleaseBuffer(numFrames);
                        }

                        packetHr = captureClient.GetNextPacketSize(out packetFrames);
                        if (packetHr < 0) break;
                    }

                    if (packetHr < 0)
                        break;

                    if (gotAudioFrames)
                    {
                        idleTicks = 0;
                        ComputeFftSpectrum(ring, ringPos, sampleRate, fftRe, fftIm, rawBars, ref agcCeilingDb);
                    }
                    else if (gotExplicitSilence || ++idleTicks >= 4)
                    {
                        // Genuine pause/silence: smoothly collapse bars back to neutral baseline dots
                        Array.Clear(rawBars);
                    }
                    else
                    {
                        // Between 20 ms Bluetooth A2DP engine packets: hold gracefully without flutter
                        for (int i = 0; i < BarCount; i++)
                            rawBars[i] *= 0.94f;
                    }

                    // Smooth temporally (fluid rise, graceful decay)
                    bool anyVisible = false;
                    for (int i = 0; i < BarCount; i++)
                    {
                        float target = rawBars[i];
                        float current = smoothBars[i];
                        float coeff = target > current ? 0.36f : (idleTicks >= 4 ? 0.16f : 0.12f);
                        float next = current + (target - current) * coeff;
                        if (next < 0.003f) next = 0f;
                        smoothBars[i] = next;
                        if (next > 0.006f) anyVisible = true;
                    }

                    // 2-pass spatial wave smoothing so adjacent capsules undulate in smooth Apple-style hills
                    for (int i = 0; i < BarCount; i++)
                    {
                        float left = i > 0 ? smoothBars[i - 1] : smoothBars[i] * 0.65f;
                        float right = i < BarCount - 1 ? smoothBars[i + 1] : smoothBars[i] * 0.65f;
                        spatialBars[i] = Math.Clamp(left * 0.22f + smoothBars[i] * 0.56f + right * 0.22f, 0f, 1f);
                    }
                    for (int i = 0; i < BarCount; i++)
                    {
                        float left = i > 0 ? spatialBars[i - 1] : spatialBars[i] * 0.80f;
                        float right = i < BarCount - 1 ? spatialBars[i + 1] : spatialBars[i] * 0.80f;
                        rawBars[i] = Math.Clamp(left * 0.14f + spatialBars[i] * 0.72f + right * 0.14f, 0f, 1f);
                    }

                    lock (_stateGate)
                    {
                        rawBars.AsSpan().CopyTo(_publishedBars);
                        _hasSignal = anyVisible;
                    }

                    // Periodically check if the preferred/default playback endpoint switched (e.g. AirPods connected mid-session)
                    if (++endpointCheckCounter >= 60)
                    {
                        endpointCheckCounter = 0;
                        using var probe = ResolveTargetEndpointSafe(enumerator);
                        if (probe.Id is not null && !string.Equals(probe.Id, activeDeviceId, StringComparison.OrdinalIgnoreCase))
                        {
                            break;
                        }
                    }

                    WaitBrief(ct, 16);
                }
            }
            catch
            {
                DecayPublishedToZero(smoothBars);
                WaitBrief(ct, 400);
            }
            finally
            {
                try { audioClient?.Stop(); } catch { }
                if (formatPtr != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(formatPtr);
                if (captureClient is not null) Marshal.ReleaseComObject(captureClient);
                if (audioClient is not null) Marshal.ReleaseComObject(audioClient);
                if (device is not null) Marshal.ReleaseComObject(device);
                if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
            }
        }
    }

    private CoreAudioInterop.IMMDevice? ResolveTargetEndpoint(CoreAudioInterop.IMMDeviceEnumerator enumerator)
    {
        Guid targetContainer;
        string? targetName;
        lock (_stateGate)
        {
            targetContainer = _targetContainerId;
            targetName = _targetFriendlyName;
        }

        // First prefer the active AirPods render endpoint when connected
        if (targetContainer != Guid.Empty || !string.IsNullOrWhiteSpace(targetName))
        {
            if (enumerator.EnumAudioEndpoints(CoreAudioInterop.EDataFlow.eRender, CoreAudioInterop.DEVICE_STATE_ACTIVE, out var collection) == 0 && collection is not null)
            {
                try
                {
                    collection.GetCount(out uint count);
                    for (uint i = 0; i < count; i++)
                    {
                        if (collection.Item(i, out var dev) != 0 || dev is null) continue;
                        bool matched = false;
                        if (dev.OpenPropertyStore(CoreAudioInterop.STGM_READ, out var props) == 0 && props is not null)
                        {
                            try
                            {
                                Guid cid = CoreAudioInterop.ReadGuidProperty(props, CoreAudioInterop.PKEY_Device_ContainerId);
                                string fname = CoreAudioInterop.ReadStringProperty(props, CoreAudioInterop.PKEY_Device_FriendlyName);
                                if (targetContainer != Guid.Empty && cid == targetContainer)
                                    matched = true;
                                else if (!string.IsNullOrWhiteSpace(targetName) &&
                                         fname.Contains(targetName, StringComparison.OrdinalIgnoreCase))
                                    matched = true;
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(props);
                            }
                        }

                        if (matched)
                            return dev;

                        Marshal.ReleaseComObject(dev);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(collection);
                }
            }
        }

        // Fallback: active default Windows playback endpoint (works even when auditioning on speakers or in Demo mode)
        if (enumerator.GetDefaultAudioEndpoint(CoreAudioInterop.EDataFlow.eRender, CoreAudioInterop.ERole.eMultimedia, out var defaultDev) == 0)
            return defaultDev;

        return null;
    }

    private readonly struct EndpointIdLease : IDisposable
    {
        private readonly CoreAudioInterop.IMMDevice? _dev;
        public string? Id { get; }
        public EndpointIdLease(CoreAudioInterop.IMMDevice? dev, string? id) { _dev = dev; Id = id; }
        public void Dispose() { if (_dev is not null) Marshal.ReleaseComObject(_dev); }
    }

    private EndpointIdLease ResolveTargetEndpointSafe(CoreAudioInterop.IMMDeviceEnumerator enumerator)
    {
        var dev = ResolveTargetEndpoint(enumerator);
        if (dev is null) return default;
        string? id = null;
        try { dev.GetId(out id); } catch { }
        return new EndpointIdLease(dev, id);
    }

    private static bool IsFloatFormat(CoreAudioInterop.WAVEFORMATEX wfx, IntPtr formatPtr)
    {
        if (wfx.wFormatTag == CoreAudioInterop.WAVE_FORMAT_IEEE_FLOAT)
            return true;
        if (wfx.wFormatTag == CoreAudioInterop.WAVE_FORMAT_EXTENSIBLE && wfx.cbSize >= 22)
        {
            var ext = Marshal.PtrToStructure<CoreAudioInterop.WAVEFORMATEXTENSIBLE>(formatPtr);
            return ext.SubFormat == CoreAudioInterop.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
        }
        return false;
    }

    private static unsafe float IngestFrames(
        IntPtr dataPtr,
        int numFrames,
        int channels,
        int bitsPerSample,
        bool isFloat,
        float[] ring,
        ref int ringPos)
    {
        float peak = 0f;
        int strideChannels = Math.Min(channels, 8);
        float invCh = 1.0f / strideChannels;

        if (isFloat && bitsPerSample == 32)
        {
            float* ptr = (float*)dataPtr;
            for (int f = 0; f < numFrames; f++)
            {
                float sum = 0f;
                int baseIdx = f * channels;
                for (int c = 0; c < strideChannels; c++)
                    sum += ptr[baseIdx + c];
                float mono = sum * invCh;
                float abs = MathF.Abs(mono);
                if (abs > peak) peak = abs;
                ring[ringPos] = mono;
                ringPos = (ringPos + 1) & (FftSize - 1);
            }
        }
        else if (bitsPerSample == 16)
        {
            short* ptr = (short*)dataPtr;
            const float inv16 = 1.0f / 32768.0f;
            for (int f = 0; f < numFrames; f++)
            {
                float sum = 0f;
                int baseIdx = f * channels;
                for (int c = 0; c < strideChannels; c++)
                    sum += ptr[baseIdx + c] * inv16;
                float mono = sum * invCh;
                float abs = MathF.Abs(mono);
                if (abs > peak) peak = abs;
                ring[ringPos] = mono;
                ringPos = (ringPos + 1) & (FftSize - 1);
            }
        }
        else if (bitsPerSample == 32)
        {
            int* ptr = (int*)dataPtr;
            const float inv32 = 1.0f / 2147483648.0f;
            for (int f = 0; f < numFrames; f++)
            {
                float sum = 0f;
                int baseIdx = f * channels;
                for (int c = 0; c < strideChannels; c++)
                    sum += ptr[baseIdx + c] * inv32;
                float mono = sum * invCh;
                float abs = MathF.Abs(mono);
                if (abs > peak) peak = abs;
                ring[ringPos] = mono;
                ringPos = (ringPos + 1) & (FftSize - 1);
            }
        }

        return peak;
    }

    private void ComputeFftSpectrum(
        float[] ring,
        int ringPos,
        int sampleRate,
        float[] re,
        float[] im,
        float[] outBars,
        ref float agcCeilingDb)
    {
        for (int i = 0; i < FftSize; i++)
        {
            int src = (ringPos + i) & (FftSize - 1);
            re[i] = ring[src] * _hannWindow[i];
            im[i] = 0f;
        }

        FftInPlace(re, im);

        double binHz = (double)sampleRate / FftSize;
        double logMin = Math.Log(MinFreqHz);
        double logMax = Math.Log(Math.Min(MaxFreqHz, sampleRate * 0.46));

        float frameMaxDb = -80.0f;
        Span<float> barDbs = stackalloc float[BarCount];

        for (int b = 0; b < BarCount; b++)
        {
            double t0 = (double)b / BarCount;
            double t1 = (double)(b + 1) / BarCount;
            double f0 = Math.Exp(logMin + (logMax - logMin) * t0);
            double f1 = Math.Exp(logMin + (logMax - logMin) * t1);

            double exactBin0 = Math.Clamp(f0 / binHz, 1.0, FftHalf - 2.0);
            double exactBin1 = Math.Clamp(f1 / binHz, exactBin0 + 0.01, FftHalf - 1.0);

            float mag;
            int i0 = (int)Math.Floor(exactBin0);
            int i1 = (int)Math.Ceiling(exactBin1);

            if (i1 - i0 <= 1)
            {
                // Sub-bin linear interpolation for smooth bass wave shape
                double centerBin = (exactBin0 + exactBin1) * 0.5;
                int lo = Math.Clamp((int)Math.Floor(centerBin), 1, FftHalf - 2);
                float frac = (float)(centerBin - lo);
                float m0 = MathF.Sqrt(re[lo] * re[lo] + im[lo] * im[lo]);
                float m1 = MathF.Sqrt(re[lo + 1] * re[lo + 1] + im[lo + 1] * im[lo + 1]);
                mag = m0 + (m1 - m0) * frac;
            }
            else
            {
                float sumSq = 0f;
                int count = 0;
                for (int k = i0; k <= i1 && k < FftHalf; k++)
                {
                    sumSq += re[k] * re[k] + im[k] * im[k];
                    count++;
                }
                mag = count > 0 ? MathF.Sqrt(sumSq / count) : 0f;
            }

            // Normalize by FFT window gain + subtle perceptual tilt (+5.5 dB toward treble, gentle sub-bass tame)
            float normMag = mag * (2.2f / FftSize);
            float db = 20.0f * MathF.Log10(MathF.Max(normMag, 1e-6f));
            float pos = (float)b / (BarCount - 1);
            float tiltDb = -2.0f + pos * 7.5f;
            db += tiltDb;

            barDbs[b] = db;
            if (db > frameMaxDb) frameMaxDb = db;
        }

        // Gentle auto-gain ceiling so both quiet acoustic tracks and mastered pop animate dynamically
        if (frameMaxDb > -52.0f)
        {
            float targetCeiling = Math.Clamp(frameMaxDb + 2.5f, -26.0f, -4.0f);
            float agcRate = targetCeiling > agcCeilingDb ? 0.18f : 0.025f;
            agcCeilingDb += (targetCeiling - agcCeilingDb) * agcRate;
        }

        float floorDb = agcCeilingDb - 40.0f;
        float invSpan = 1.0f / MathF.Max(18.0f, agcCeilingDb - floorDb);

        for (int b = 0; b < BarCount; b++)
        {
            float norm = Math.Clamp((barDbs[b] - floorDb) * invSpan, 0f, 1f);
            // Musical S-curve response for vivid peaks and crisp valleys like iOS 27
            outBars[b] = MathF.Pow(norm, 1.32f);
        }
    }

    private static void FftInPlace(float[] re, float[] im)
    {
        int n = re.Length;
        int j = 0;
        for (int i = 1; i < n; i++)
        {
            int bit = n >> 1;
            while ((j & bit) != 0)
            {
                j ^= bit;
                bit >>= 1;
            }
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            float angle = -2.0f * MathF.PI / len;
            float wLenRe = MathF.Cos(angle);
            float wLenIm = MathF.Sin(angle);
            int half = len >> 1;

            for (int i = 0; i < n; i += len)
            {
                float wRe = 1.0f;
                float wIm = 0.0f;
                for (int k = 0; k < half; k++)
                {
                    int u = i + k;
                    int v = u + half;
                    float tRe = re[v] * wRe - im[v] * wIm;
                    float tIm = re[v] * wIm + im[v] * wRe;
                    re[v] = re[u] - tRe;
                    im[v] = im[u] - tIm;
                    re[u] += tRe;
                    im[u] += tIm;

                    float nextWRe = wRe * wLenRe - wIm * wLenIm;
                    wIm = wRe * wLenIm + wIm * wLenRe;
                    wRe = nextWRe;
                }
            }
        }
    }

    private void DecayPublishedToZero(float[] smoothBars)
    {
        Array.Clear(smoothBars);
        lock (_stateGate)
        {
            Array.Clear(_publishedBars);
            _hasSignal = false;
        }
    }

    private static void WaitBrief(CancellationToken ct, int ms)
    {
        try { ct.WaitHandle.WaitOne(ms); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}

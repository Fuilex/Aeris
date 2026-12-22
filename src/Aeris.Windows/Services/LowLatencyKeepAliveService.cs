using System.Runtime.InteropServices;
using Aeris.Windows.Interop;

namespace Aeris.Windows.Services;

public sealed record LowLatencyStateSnapshot(
    bool AudioKeepAliveRequested,
    bool AudioKeepAliveRunning,
    bool MicKeepAliveRequested,
    bool MicKeepAliveActive,
    DateTimeOffset? MicKeepAliveAutoStopAtUtc,
    string? ActiveEndpointName);

/// <summary>
/// Independent Low Audio Latency (silent WASAPI render keep-alive on AirPods A2DP endpoint)
/// and Low Mic Latency state manager with explicit safety timeout (W15).
/// Both features are strictly OFF by default and automatically halt on disconnect, sleep, or battery saver.
/// </summary>
public sealed class LowLatencyKeepAliveService : IDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _audioCts;
    private Task? _audioTask;
    private Timer? _micTimeoutTimer;
    private bool _audioRequested;
    private bool _audioRunning;
    private bool _micRequested;
    private bool _micActive;
    private DateTimeOffset? _micAutoStopUtc;
    private string? _endpointId;
    private string? _endpointName;
    private bool _suppressedByPowerState;
    private bool _disposed;

    public event EventHandler<LowLatencyStateSnapshot>? StateChanged;

    public LowLatencyStateSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return new LowLatencyStateSnapshot(
                    _audioRequested,
                    _audioRunning,
                    _micRequested,
                    _micActive,
                    _micAutoStopUtc,
                    _endpointName);
            }
        }
    }

    public void UpdateTargetEndpoint(string? endpointId, string? endpointName, bool isConnected)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _endpointId = isConnected ? endpointId : null;
            _endpointName = isConnected ? endpointName : null;
            ReconcileLocked();
        }
    }

    public void Configure(bool lowAudioLatency, bool lowMicLatency, int micTimeoutMinutes = 30)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _audioRequested = lowAudioLatency;
            _micRequested = lowMicLatency;
            int clampedMin = Math.Clamp(micTimeoutMinutes, 5, 180);
            if (_micRequested)
            {
                _micAutoStopUtc = DateTimeOffset.UtcNow.AddMinutes(clampedMin);
                _micTimeoutTimer?.Dispose();
                _micTimeoutTimer = new Timer(_ => OnMicKeepAliveTimedOut(), null, TimeSpan.FromMinutes(clampedMin), Timeout.InfiniteTimeSpan);
            }
            else
            {
                _micAutoStopUtc = null;
                _micTimeoutTimer?.Dispose();
                _micTimeoutTimer = null;
            }
            ReconcileLocked();
        }
    }

    public void SetPowerSuppression(bool suppressed)
    {
        lock (_gate)
        {
            if (_disposed || _suppressedByPowerState == suppressed) return;
            _suppressedByPowerState = suppressed;
            ReconcileLocked();
        }
    }

    private void OnMicKeepAliveTimedOut()
    {
        lock (_gate)
        {
            if (!_micRequested) return;
            _micRequested = false;
            _micActive = false;
            _micAutoStopUtc = null;
            _micTimeoutTimer?.Dispose();
            _micTimeoutTimer = null;
        }
        RaiseChanged();
    }

    private void ReconcileLocked()
    {
        bool shouldRunAudio = _audioRequested && !_suppressedByPowerState && !string.IsNullOrWhiteSpace(_endpointId);
        bool shouldRunMic = _micRequested && !_suppressedByPowerState && !string.IsNullOrWhiteSpace(_endpointId);

        _micActive = shouldRunMic;

        if (shouldRunAudio)
        {
            if (_audioCts is null || _audioCts.IsCancellationRequested)
            {
                string epId = _endpointId!;
                _audioCts = new CancellationTokenSource();
                var ct = _audioCts.Token;
                _audioTask = Task.Run(() => RunSilentRenderKeepAlive(epId, ct), ct);
            }
        }
        else
        {
            StopAudioLocked();
        }

        RaiseChanged();
    }

    private void StopAudioLocked()
    {
        if (_audioCts is not null)
        {
            try { _audioCts.Cancel(); } catch { }
            _audioCts.Dispose();
            _audioCts = null;
        }
        _audioRunning = false;
    }

    /// <summary>
    /// Opens a shared-mode WASAPI render stream on the AirPods A2DP endpoint and feeds zeroed frames
    /// with AUDCLNT_BUFFERFLAGS_SILENT every 40 ms so Windows does not suspend the A2DP stream between sounds.
    /// Zero audible output, negligible CPU, instantly released on disconnect or toggle OFF.
    /// </summary>
    private void RunSilentRenderKeepAlive(string endpointId, CancellationToken ct)
    {
        CoreAudioInterop.IMMDeviceEnumerator? enumerator = null;
        CoreAudioInterop.IMMDevice? device = null;
        CoreAudioInterop.IAudioClient? audioClient = null;
        CoreAudioInterop.IAudioRenderClient? renderClient = null;
        IntPtr mixFmtPtr = IntPtr.Zero;

        try
        {
            enumerator = (CoreAudioInterop.IMMDeviceEnumerator)new CoreAudioInterop.MMDeviceEnumeratorComObject();
            if (enumerator.GetDevice(endpointId, out device) != 0 || device is null)
                return;

            Guid iidClient = CoreAudioInterop.IID_IAudioClient;
            if (device.Activate(ref iidClient, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out var clientObj) != 0 ||
                clientObj is not CoreAudioInterop.IAudioClient client)
                return;
            audioClient = client;

            if (audioClient.GetMixFormat(out mixFmtPtr) != 0 || mixFmtPtr == IntPtr.Zero)
                return;

            long hnsBuffer = 1_000_000; // 100 ms shared buffer
            if (audioClient.Initialize(CoreAudioInterop.AUDCLNT_SHAREMODE_SHARED, 0, hnsBuffer, 0, mixFmtPtr, IntPtr.Zero) != 0)
                return;

            if (audioClient.GetBufferSize(out uint bufferFrames) != 0 || bufferFrames == 0)
                return;

            Guid iidRender = CoreAudioInterop.IID_IAudioRenderClient;
            if (audioClient.GetService(ref iidRender, out var renderObj) != 0 ||
                renderObj is not CoreAudioInterop.IAudioRenderClient rc)
                return;
            renderClient = rc;

            // Pre-fill silence and start stream
            if (renderClient.GetBuffer(bufferFrames, out _) == 0)
                renderClient.ReleaseBuffer(bufferFrames, CoreAudioInterop.AUDCLNT_BUFFERFLAGS_SILENT);

            if (audioClient.Start() != 0)
                return;

            lock (_gate) _audioRunning = true;
            RaiseChanged();

            while (!ct.IsCancellationRequested)
            {
                if (audioClient.GetCurrentPadding(out uint padding) != 0)
                    break;
                uint avail = bufferFrames > padding ? bufferFrames - padding : 0;
                if (avail > 0)
                {
                    if (renderClient.GetBuffer(avail, out _) != 0)
                        break;
                    if (renderClient.ReleaseBuffer(avail, CoreAudioInterop.AUDCLNT_BUFFERFLAGS_SILENT) != 0)
                        break;
                }
                ct.WaitHandle.WaitOne(40);
            }
        }
        catch
        {
            // Device removed or session interrupted
        }
        finally
        {
            if (audioClient is not null)
            {
                try { audioClient.Stop(); } catch { }
            }
            if (mixFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFmtPtr);
            if (renderClient is not null) try { Marshal.ReleaseComObject(renderClient); } catch { }
            if (audioClient is not null) try { Marshal.ReleaseComObject(audioClient); } catch { }
            if (device is not null) try { Marshal.ReleaseComObject(device); } catch { }
            if (enumerator is not null) try { Marshal.ReleaseComObject(enumerator); } catch { }

            lock (_gate) _audioRunning = false;
            RaiseChanged();
        }
    }

    private void RaiseChanged() => StateChanged?.Invoke(this, Snapshot);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _micTimeoutTimer?.Dispose();
            _micTimeoutTimer = null;
            StopAudioLocked();
        }
    }
}

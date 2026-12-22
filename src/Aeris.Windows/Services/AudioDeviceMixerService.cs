using System.Runtime.InteropServices;
using Aeris.Audio;
using Aeris.Core.Models;
using Aeris.Windows.Interop;

namespace Aeris.Windows.Services;

public sealed record MixerEndpointCandidate(
    string DeviceId,
    string FriendlyName,
    bool IsOutputLoopback,
    bool IsTargetAirPodsOutput);

/// <summary>
/// WASAPI multi-source audio mixer routing selected capture/loopback devices into the connected AirPods (W17).
/// Strictly blocks feedback loops (refuses to loop the target AirPods render endpoint back into itself),
/// starts newly enabled sources at safe 15% gain, applies soft peak limiting, and preserves user picks on unplug.
/// </summary>
public sealed class AudioDeviceMixerService : IDisposable
{
    private readonly AudioMixerEngine _engine = new();
    private readonly object _gate = new();
    private string? _targetRenderDeviceId;
    private CancellationTokenSource? _runCts;
    private Task? _runTask;
    private bool _disposed;

    public AudioMixerEngine Engine => _engine;
    public event EventHandler<MixerTelemetry>? TelemetryChanged;

    public IReadOnlyList<MixerEndpointCandidate> EnumerateCandidateSources(string? targetAirPodsRenderId)
    {
        var list = new List<MixerEndpointCandidate>();
        CoreAudioInterop.IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (CoreAudioInterop.IMMDeviceEnumerator)new CoreAudioInterop.MMDeviceEnumeratorComObject();
            EnumFlow(enumerator, CoreAudioInterop.EDataFlow.eCapture, isLoopback: false, targetAirPodsRenderId, list);
            EnumFlow(enumerator, CoreAudioInterop.EDataFlow.eRender, isLoopback: true, targetAirPodsRenderId, list);
        }
        catch
        {
            // Ignore COM failures
        }
        finally
        {
            if (enumerator is not null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
        return list;
    }

    private static void EnumFlow(
        CoreAudioInterop.IMMDeviceEnumerator enumerator,
        CoreAudioInterop.EDataFlow flow,
        bool isLoopback,
        string? targetRenderId,
        List<MixerEndpointCandidate> dst)
    {
        if (enumerator.EnumAudioEndpoints(flow, CoreAudioInterop.DEVICE_STATE_ACTIVE, out var col) != 0)
            return;
        try
        {
            col.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (col.Item(i, out var dev) != 0) continue;
                try
                {
                    dev.GetId(out string id);
                    string name = string.Empty;
                    if (dev.OpenPropertyStore(CoreAudioInterop.STGM_READ, out var props) == 0)
                    {
                        try { name = CoreAudioInterop.ReadStringProperty(props, CoreAudioInterop.PKEY_Device_FriendlyName); }
                        finally { Marshal.ReleaseComObject(props); }
                    }
                    bool isTarget = !string.IsNullOrWhiteSpace(targetRenderId) &&
                                    string.Equals(id, targetRenderId, StringComparison.OrdinalIgnoreCase);
                    dst.Add(new MixerEndpointCandidate(
                        id ?? string.Empty,
                        string.IsNullOrWhiteSpace(name) ? (id ?? "Audio Device") : name,
                        isLoopback,
                        isTarget));
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
        }
        finally { Marshal.ReleaseComObject(col); }
    }

    public void ApplyConfiguration(string? targetRenderDeviceId, bool enabled, IReadOnlyList<MixerSourcePreference> sources)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _targetRenderDeviceId = targetRenderDeviceId;
            _engine.SetTargetRenderDevice(targetRenderDeviceId);
            _engine.MasterEnabled = enabled;

            var activeIds = EnumerateCandidateSources(targetRenderDeviceId)
                .Select(c => c.DeviceId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var src in sources)
            {
                bool connected = activeIds.Contains(src.DeviceId);
                _engine.TryUpsertSource(new MixerSourceConfig
                {
                    DeviceId = src.DeviceId,
                    DisplayName = src.DisplayName,
                    IsOutputLoopback = src.IsOutputLoopback,
                    Enabled = src.Enabled,
                    Gain01 = src.Gain01,
                    Muted = src.Muted,
                    Solo = src.Solo,
                    IsConnected = connected
                }, out _);
            }

            bool hasActiveSources = enabled &&
                !string.IsNullOrWhiteSpace(targetRenderDeviceId) &&
                _engine.GetSources().Any(s => s.Enabled && s.IsConnected && !s.Muted);

            if (hasActiveSources)
            {
                StartWorkerLocked();
            }
            else
            {
                StopWorkerLocked();
            }
        }
        TelemetryChanged?.Invoke(this, _engine.GetTelemetry());
    }

    public void Stop()
    {
        lock (_gate)
        {
            _engine.MasterEnabled = false;
            StopWorkerLocked();
        }
        TelemetryChanged?.Invoke(this, _engine.GetTelemetry());
    }

    private void StartWorkerLocked()
    {
        if (_runCts is not null && !_runCts.IsCancellationRequested) return;
        _runCts = new CancellationTokenSource();
        var ct = _runCts.Token;
        string targetId = _targetRenderDeviceId!;
        _runTask = Task.Run(() => RunMixLoop(targetId, ct), ct);
    }

    private void StopWorkerLocked()
    {
        if (_runCts is not null)
        {
            try { _runCts.Cancel(); } catch { }
            _runCts.Dispose();
            _runCts = null;
        }
    }

    private void RunMixLoop(string targetRenderDeviceId, CancellationToken ct)
    {
        // Opens shared-mode WASAPI render on AirPods + capture/loopback streams on enabled non-target sources.
        CoreAudioInterop.IMMDeviceEnumerator? enumerator = null;
        CoreAudioInterop.IMMDevice? renderDev = null;
        CoreAudioInterop.IAudioClient? renderClient = null;
        CoreAudioInterop.IAudioRenderClient? renderSvc = null;
        IntPtr renderFmtPtr = IntPtr.Zero;
        var captures = new List<CaptureHolder>();

        try
        {
            enumerator = (CoreAudioInterop.IMMDeviceEnumerator)new CoreAudioInterop.MMDeviceEnumeratorComObject();
            if (enumerator.GetDevice(targetRenderDeviceId, out renderDev) != 0 || renderDev is null)
                return;

            Guid iidClient = CoreAudioInterop.IID_IAudioClient;
            if (renderDev.Activate(ref iidClient, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out var rcObj) != 0 ||
                rcObj is not CoreAudioInterop.IAudioClient rc)
                return;
            renderClient = rc;

            if (renderClient.GetMixFormat(out renderFmtPtr) != 0 || renderFmtPtr == IntPtr.Zero)
                return;

            var rFmt = Marshal.PtrToStructure<CoreAudioInterop.WAVEFORMATEX>(renderFmtPtr);
            int channels = Math.Max(1, (int)rFmt.nChannels);
            if (renderClient.Initialize(CoreAudioInterop.AUDCLNT_SHAREMODE_SHARED, 0, 400_000 /* 40 ms */, 0, renderFmtPtr, IntPtr.Zero) != 0)
                return;
            if (renderClient.GetBufferSize(out uint outBufFrames) != 0 || outBufFrames == 0)
                return;

            Guid iidRender = CoreAudioInterop.IID_IAudioRenderClient;
            if (renderClient.GetService(ref iidRender, out var rsObj) != 0 ||
                rsObj is not CoreAudioInterop.IAudioRenderClient rs)
                return;
            renderSvc = rs;

            foreach (var src in _engine.GetSources())
            {
                if (!src.Enabled || !src.IsConnected) continue;
                if (string.Equals(src.DeviceId, targetRenderDeviceId, StringComparison.OrdinalIgnoreCase)) continue;
                var holder = CaptureHolder.TryOpen(enumerator, src.DeviceId, src.IsOutputLoopback);
                if (holder is not null) captures.Add(holder);
            }

            if (captures.Count == 0 || renderClient.Start() != 0)
                return;

            float[] monoMix = new float[4096];
            var frameInputs = new List<(string DeviceId, float[] Samples)>(captures.Count);
            long lastTelemetryTick = Environment.TickCount64;

            while (!ct.IsCancellationRequested && _engine.MasterEnabled)
            {
                if (renderClient.GetCurrentPadding(out uint padding) != 0) break;
                uint space = outBufFrames > padding ? outBufFrames - padding : 0;
                int wantFrames = (int)Math.Min(space, (uint)monoMix.Length);
                if (wantFrames >= 128)
                {
                    frameInputs.Clear();
                    foreach (var cap in captures)
                    {
                        cap.ReadInto(wantFrames);
                        frameInputs.Add((cap.DeviceId, cap.Scratch));
                    }

                    Span<float> mixed = monoMix.AsSpan(0, wantFrames);
                    _engine.MixFrame(frameInputs, mixed);

                    if (renderSvc.GetBuffer((uint)wantFrames, out IntPtr dstPtr) == 0 && dstPtr != IntPtr.Zero)
                    {
                        unsafe
                        {
                            float* dst = (float*)dstPtr;
                            for (int i = 0; i < wantFrames; i++)
                            {
                                float s = mixed[i];
                                for (int ch = 0; ch < channels; ch++)
                                    dst[i * channels + ch] = s;
                            }
                        }
                        renderSvc.ReleaseBuffer((uint)wantFrames, 0);
                    }
                    else
                    {
                        _engine.RecordDropout();
                    }
                }

                long now = Environment.TickCount64;
                if (now - lastTelemetryTick >= 1000)
                {
                    lastTelemetryTick = now;
                    TelemetryChanged?.Invoke(this, _engine.GetTelemetry(estimatedLatencyMs: 25.0));
                }

                ct.WaitHandle.WaitOne(10);
            }
        }
        catch
        {
            _engine.RecordDropout();
        }
        finally
        {
            foreach (var c in captures) c.Dispose();
            if (renderClient is not null) try { renderClient.Stop(); } catch { }
            if (renderFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(renderFmtPtr);
            if (renderSvc is not null) try { Marshal.ReleaseComObject(renderSvc); } catch { }
            if (renderClient is not null) try { Marshal.ReleaseComObject(renderClient); } catch { }
            if (renderDev is not null) try { Marshal.ReleaseComObject(renderDev); } catch { }
            if (enumerator is not null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
    }

    private sealed class CaptureHolder : IDisposable
    {
        public string DeviceId { get; }
        public float[] Scratch { get; } = new float[4096];
        private CoreAudioInterop.IMMDevice? _dev;
        private CoreAudioInterop.IAudioClient? _client;
        private CoreAudioInterop.IAudioCaptureClient? _cap;
        private IntPtr _fmtPtr;
        private int _channels;

        private CaptureHolder(string id, CoreAudioInterop.IMMDevice dev, CoreAudioInterop.IAudioClient client, CoreAudioInterop.IAudioCaptureClient cap, IntPtr fmtPtr, int channels)
        {
            DeviceId = id;
            _dev = dev;
            _client = client;
            _cap = cap;
            _fmtPtr = fmtPtr;
            _channels = Math.Max(1, channels);
        }

        public static CaptureHolder? TryOpen(CoreAudioInterop.IMMDeviceEnumerator enumerator, string deviceId, bool loopback)
        {
            CoreAudioInterop.IMMDevice? dev = null;
            CoreAudioInterop.IAudioClient? client = null;
            CoreAudioInterop.IAudioCaptureClient? cap = null;
            IntPtr fmtPtr = IntPtr.Zero;
            try
            {
                if (enumerator.GetDevice(deviceId, out dev) != 0 || dev is null) return null;
                Guid iid = CoreAudioInterop.IID_IAudioClient;
                if (dev.Activate(ref iid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 ||
                    obj is not CoreAudioInterop.IAudioClient ac) return null;
                client = ac;

                if (client.GetMixFormat(out fmtPtr) != 0 || fmtPtr == IntPtr.Zero) return null;
                var fmt = Marshal.PtrToStructure<CoreAudioInterop.WAVEFORMATEX>(fmtPtr);
                uint flags = loopback ? CoreAudioInterop.AUDCLNT_STREAMFLAGS_LOOPBACK : 0;
                if (client.Initialize(CoreAudioInterop.AUDCLNT_SHAREMODE_SHARED, flags, 400_000, 0, fmtPtr, IntPtr.Zero) != 0)
                    return null;

                Guid capIid = CoreAudioInterop.IID_IAudioCaptureClient;
                if (client.GetService(ref capIid, out var capObj) != 0 ||
                    capObj is not CoreAudioInterop.IAudioCaptureClient cc) return null;
                cap = cc;
                if (client.Start() != 0) return null;

                return new CaptureHolder(deviceId, dev, client, cap, fmtPtr, fmt.nChannels);
            }
            catch
            {
                if (fmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fmtPtr);
                if (cap is not null) try { Marshal.ReleaseComObject(cap); } catch { }
                if (client is not null) try { Marshal.ReleaseComObject(client); } catch { }
                if (dev is not null) try { Marshal.ReleaseComObject(dev); } catch { }
                return null;
            }
        }

        public void ReadInto(int maxFrames)
        {
            Array.Clear(Scratch, 0, Math.Min(maxFrames, Scratch.Length));
            if (_cap is null) return;
            int written = 0;
            while (written < maxFrames && _cap.GetNextPacketSize(out uint packetFrames) == 0 && packetFrames > 0)
            {
                if (_cap.GetBuffer(out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _) != 0)
                    break;
                try
                {
                    bool silent = (flags & CoreAudioInterop.AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                    int take = (int)Math.Min(numFrames, (uint)(maxFrames - written));
                    if (!silent && dataPtr != IntPtr.Zero)
                    {
                        unsafe
                        {
                            float* src = (float*)dataPtr;
                            for (int i = 0; i < take; i++)
                            {
                                float sum = 0f;
                                for (int ch = 0; ch < _channels; ch++)
                                    sum += src[i * _channels + ch];
                                Scratch[written + i] = sum / _channels;
                            }
                        }
                    }
                    written += take;
                }
                finally
                {
                    _cap.ReleaseBuffer(numFrames);
                }
            }
        }

        public void Dispose()
        {
            if (_client is not null) try { _client.Stop(); } catch { }
            if (_fmtPtr != IntPtr.Zero) { Marshal.FreeCoTaskMem(_fmtPtr); _fmtPtr = IntPtr.Zero; }
            if (_cap is not null) { try { Marshal.ReleaseComObject(_cap); } catch { } _cap = null; }
            if (_client is not null) { try { Marshal.ReleaseComObject(_client); } catch { } _client = null; }
            if (_dev is not null) { try { Marshal.ReleaseComObject(_dev); } catch { } _dev = null; }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopWorkerLocked();
        }
    }
}

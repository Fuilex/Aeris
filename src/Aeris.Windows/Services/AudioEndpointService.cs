using System.Runtime.InteropServices;
using Aeris.Windows.Interop;

namespace Aeris.Windows.Services;

public enum FindMyChannel
{
    Both = 0,
    Left = 1,
    Right = 2
}

public sealed record VolumeState(float Level, bool IsMuted, bool IsAvailable, string? EndpointName);

/// <summary>
/// Controls volume strictly on the connected AirPods render endpoint matched by
/// PKEY_Device_ContainerId so external desktop speakers are never modified.
/// </summary>
public sealed class AudioEndpointService : CoreAudioInterop.IMMNotificationClient, CoreAudioInterop.IAudioEndpointVolumeCallback, IDisposable
{
    private static readonly Guid AudioEndpointVolumeIid = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Guid AerisVolumeContext = new("C8E51A12-7E91-4B3C-9E3A-1D02F870B521");

    private CoreAudioInterop.IMMDeviceEnumerator? _enumerator;
    private CoreAudioInterop.IAudioEndpointVolume? _activeVolume;
    private Guid _targetContainerId;
    private string? _targetDeviceName;
    private string? _activeEndpointName;
    private readonly object _gate = new();
    private CancellationTokenSource? _findMyCts;
    private bool _disposed;

    public bool IsFindMyPlaying => _findMyCts is { IsCancellationRequested: false };

    public event EventHandler<VolumeState>? VolumeChanged;
    public event EventHandler? EndpointTopologyChanged;

    public VolumeState CurrentState { get; private set; } = new(0f, false, false, null);

    public void Initialize()
    {
        lock (_gate)
        {
            if (_enumerator is not null) return;
            try
            {
                _enumerator = (CoreAudioInterop.IMMDeviceEnumerator)new CoreAudioInterop.MMDeviceEnumeratorComObject();
                _enumerator.RegisterEndpointNotificationCallback(this);
            }
            catch
            {
                _enumerator = null;
            }
        }
    }

    public void SetTargetDeviceContainer(Guid containerId, string? fallbackDeviceName = null)
    {
        lock (_gate)
        {
            if (_targetContainerId == containerId &&
                string.Equals(_targetDeviceName, fallbackDeviceName, StringComparison.OrdinalIgnoreCase) &&
                (containerId == Guid.Empty || _activeVolume is not null))
            {
                return;
            }
            _targetContainerId = containerId;
            _targetDeviceName = fallbackDeviceName;
            RebindEndpointLocked();
        }
    }

    /// <summary>
    /// Invokes Windows btha2dp.sys / bthhfenum KSPROPERTY_ONESHOT_RECONNECT directly on the paired
    /// AirPods audio endpoint(s). This is the exact kernel mechanism Windows 11 Quick Settings uses
    /// to establish a full A2DP + HFP audio session and pull AirPods cleanly from a nearby iPhone.
    /// </summary>
    public bool TriggerBluetoothReconnect(Guid containerId, string? fallbackDeviceName) =>
        SendBtAudioOneShotProperty(containerId, fallbackDeviceName, CoreAudioInterop.KSPROPERTY_ONESHOT_RECONNECT);

    public bool TriggerBluetoothDisconnect(Guid containerId, string? fallbackDeviceName) =>
        SendBtAudioOneShotProperty(containerId, fallbackDeviceName, CoreAudioInterop.KSPROPERTY_ONESHOT_DISCONNECT);

    private bool SendBtAudioOneShotProperty(Guid containerId, string? fallbackDeviceName, uint propertyId)
    {
        if (containerId == Guid.Empty && string.IsNullOrWhiteSpace(fallbackDeviceName))
            return false;

        lock (_gate)
        {
            if (_enumerator is null) return false;
            if (_enumerator.EnumAudioEndpoints(
                    CoreAudioInterop.EDataFlow.eRender,
                    CoreAudioInterop.DEVICE_STATE_ACTIVE_OR_UNPLUGGED,
                    out var collection) != 0)
            {
                return false;
            }

            try
            {
                collection.GetCount(out uint count);
                var matchedStereo = new List<CoreAudioInterop.IMMDevice>();
                var matchedOther = new List<CoreAudioInterop.IMMDevice>();

                for (uint i = 0; i < count; i++)
                {
                    if (collection.Item(i, out var dev) != 0) continue;
                    bool keep = false;
                    try
                    {
                        if (dev.OpenPropertyStore(CoreAudioInterop.STGM_READ, out var props) == 0)
                        {
                            try
                            {
                                Guid cid = CoreAudioInterop.ReadGuidProperty(props, CoreAudioInterop.PKEY_Device_ContainerId);
                                string name = CoreAudioInterop.ReadStringProperty(props, CoreAudioInterop.PKEY_Device_FriendlyName);
                                bool isMatch = (containerId != Guid.Empty && cid == containerId) ||
                                    (!string.IsNullOrWhiteSpace(fallbackDeviceName) &&
                                     !string.IsNullOrWhiteSpace(name) &&
                                     name.Contains(fallbackDeviceName, StringComparison.OrdinalIgnoreCase));

                                if (isMatch)
                                {
                                    bool isHandsFree = name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase);
                                    if (!isHandsFree) matchedStereo.Add(dev);
                                    else matchedOther.Add(dev);
                                    keep = true;
                                }
                            }
                            finally { Marshal.ReleaseComObject(props); }
                        }
                    }
                    finally
                    {
                        if (!keep) Marshal.ReleaseComObject(dev);
                    }
                }

                bool anySent = false;
                try
                {
                    // Trigger Stereo A2DP first so Windows brings up high-quality A2DP + AVRCP + HFP cleanly.
                    foreach (var dev in matchedStereo)
                    {
                        if (InvokeKsBtProperty(_enumerator, dev, propertyId))
                            anySent = true;
                    }
                    // If Stereo A2DP wasn't present or didn't accept, try remaining matching endpoints.
                    if (!anySent)
                    {
                        foreach (var dev in matchedOther)
                        {
                            if (InvokeKsBtProperty(_enumerator, dev, propertyId))
                                anySent = true;
                        }
                    }
                }
                finally
                {
                    foreach (var d in matchedStereo) Marshal.ReleaseComObject(d);
                    foreach (var d in matchedOther) Marshal.ReleaseComObject(d);
                }

                return anySent;
            }
            finally
            {
                Marshal.ReleaseComObject(collection);
            }
        }
    }

    private static bool InvokeKsBtProperty(
        CoreAudioInterop.IMMDeviceEnumerator enumerator,
        CoreAudioInterop.IMMDevice endpoint,
        uint propertyId)
    {
        Guid topoIid = CoreAudioInterop.IID_IDeviceTopology;
        if (endpoint.Activate(ref topoIid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out object topoObj) != 0 ||
            topoObj is not CoreAudioInterop.IDeviceTopology topo)
        {
            return false;
        }

        try
        {
            if (topo.GetConnectorCount(out uint connCount) != 0 || connCount == 0)
                return false;

            if (topo.GetConnector(0, out var connector) != 0 || connector is null)
                return false;

            try
            {
                if (connector.GetDeviceIdConnectedTo(out string adapterDeviceId) != 0 ||
                    string.IsNullOrWhiteSpace(adapterDeviceId))
                {
                    return false;
                }

                if (enumerator.GetDevice(adapterDeviceId, out var adapterDevice) != 0 || adapterDevice is null)
                    return false;

                try
                {
                    Guid ksIid = CoreAudioInterop.IID_IKsControl;
                    if (adapterDevice.Activate(ref ksIid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out object ksObj) != 0 ||
                        ksObj is not CoreAudioInterop.IKsControl ksControl)
                    {
                        return false;
                    }

                    try
                    {
                        var prop = new CoreAudioInterop.KSIDENTIFIER
                        {
                            Set = CoreAudioInterop.KSPROPSETID_BtAudio,
                            Id = propertyId,
                            Flags = CoreAudioInterop.KSPROPERTY_TYPE_GET
                        };
                        int hr = ksControl.KsProperty(
                            ref prop,
                            (uint)Marshal.SizeOf<CoreAudioInterop.KSIDENTIFIER>(),
                            IntPtr.Zero,
                            0,
                            out _);
                        return hr == 0;
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(ksControl);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(adapterDevice);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(connector);
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.ReleaseComObject(topo);
        }
    }

    public bool SetVolume(float level01)
    {
        float clamped = Math.Clamp(level01, 0f, 1f);
        lock (_gate)
        {
            if (_activeVolume is null) return false;
            try
            {
                Guid ctx = AerisVolumeContext;
                _activeVolume.SetMasterVolumeLevelScalar(clamped, ref ctx);
                CurrentState = CurrentState with { Level = clamped };
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public bool SetMute(bool muted)
    {
        lock (_gate)
        {
            if (_activeVolume is null) return false;
            try
            {
                Guid ctx = AerisVolumeContext;
                _activeVolume.SetMute(muted, ref ctx);
                CurrentState = CurrentState with { IsMuted = muted };
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public bool ToggleMute()
    {
        return SetMute(!CurrentState.IsMuted);
    }

    /// <summary>
    /// Reads current Left-Right stereo channel balance on the connected AirPods endpoint (-1.0 = Left, 0.0 = Center, +1.0 = Right).
    /// </summary>
    public float GetStereoBalance()
    {
        lock (_gate)
        {
            if (_activeVolume is null) return 0f;
            try
            {
                if (_activeVolume.GetChannelCount(out uint ch) != 0 || ch < 2) return 0f;
                if (_activeVolume.GetChannelVolumeLevelScalar(0, out float l) != 0 ||
                    _activeVolume.GetChannelVolumeLevelScalar(1, out float r) != 0)
                    return 0f;

                float max = MathF.Max(l, r);
                if (max <= 0.001f) return 0f;
                return Math.Clamp((r - l) / max, -1f, 1f);
            }
            catch
            {
                return 0f;
            }
        }
    }

    /// <summary>
    /// Sets Left-Right stereo audio balance on the connected AirPods endpoint (-1.0 = Left, 0.0 = Center, +1.0 = Right),
    /// preserving the active master volume ceiling (matching iOS Accessibility -> Audio Balance).
    /// </summary>
    public bool SetStereoBalance(float balance)
    {
        float b = Math.Clamp(balance, -1f, 1f);
        lock (_gate)
        {
            if (_activeVolume is null) return false;
            try
            {
                if (_activeVolume.GetChannelCount(out uint ch) != 0 || ch < 2) return false;
                _activeVolume.GetMasterVolumeLevelScalar(out float master);
                float ceiling = Math.Clamp(master, 0.05f, 1f);
                float leftScalar = b > 0f ? ceiling * (1f - b) : ceiling;
                float rightScalar = b < 0f ? ceiling * (1f + b) : ceiling;
                Guid ctx = AerisVolumeContext;
                _activeVolume.SetChannelVolumeLevelScalar(0, Math.Clamp(leftScalar, 0f, 1f), ref ctx);
                _activeVolume.SetChannelVolumeLevelScalar(1, Math.Clamp(rightScalar, 0f, 1f), ref ctx);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public void StopFindMyChime()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _findMyCts;
            _findMyCts = null;
        }
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
    }

    /// <summary>
    /// Plays an escalating Apple Find My AirPods locator chime directly through the connected AirPods
    /// WASAPI render endpoint, panned strictly to Left, Right, or Both earbuds.
    /// </summary>
    public async Task PlayFindMyChimeAsync(FindMyChannel channel, int durationSeconds = 12)
    {
        StopFindMyChime();

        var cts = new CancellationTokenSource();
        Guid containerId;
        string? fallbackName;
        lock (_gate)
        {
            if (_disposed || _enumerator is null) { cts.Dispose(); return; }
            _findMyCts = cts;
            containerId = _targetContainerId;
            fallbackName = _targetDeviceName;
        }

        try
        {
            await Task.Run(() => RenderFindMyChimeBlocking(containerId, fallbackName, channel, durationSeconds, cts.Token), cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_findMyCts, cts))
                    _findMyCts = null;
            }
            cts.Dispose();
        }
    }

    private void RenderFindMyChimeBlocking(
        Guid containerId,
        string? fallbackName,
        FindMyChannel channel,
        int durationSeconds,
        CancellationToken ct)
    {
        CoreAudioInterop.IMMDevice? device = null;
        CoreAudioInterop.IAudioClient? audioClient = null;
        CoreAudioInterop.IAudioRenderClient? renderClient = null;
        IntPtr formatPtr = IntPtr.Zero;

        try
        {
            var enumerator = (CoreAudioInterop.IMMDeviceEnumerator)new CoreAudioInterop.MMDeviceEnumeratorComObject();
            try
            {
                device = containerId != Guid.Empty
                    ? FindRenderEndpointByContainer(enumerator, containerId, out _)
                    : null;
                if (device is null && !string.IsNullOrWhiteSpace(fallbackName))
                    device = FindRenderEndpointByName(enumerator, fallbackName, out _);
                if (device is null) return;

                Guid iidClient = CoreAudioInterop.IID_IAudioClient;
                if (device.Activate(ref iidClient, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out object clientObj) != 0 ||
                    clientObj is not CoreAudioInterop.IAudioClient ac)
                    return;
                audioClient = ac;

                if (audioClient.GetMixFormat(out formatPtr) != 0 || formatPtr == IntPtr.Zero)
                    return;

                var wfx = Marshal.PtrToStructure<CoreAudioInterop.WAVEFORMATEX>(formatPtr);
                bool isFloat = wfx.wFormatTag == CoreAudioInterop.WAVE_FORMAT_IEEE_FLOAT;
                if (wfx.wFormatTag == CoreAudioInterop.WAVE_FORMAT_EXTENSIBLE)
                {
                    var ext = Marshal.PtrToStructure<CoreAudioInterop.WAVEFORMATEXTENSIBLE>(formatPtr);
                    isFloat = ext.SubFormat == CoreAudioInterop.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
                }
                int channels = Math.Max(1, (int)wfx.nChannels);
                int sampleRate = Math.Max(8000, (int)wfx.nSamplesPerSec);

                // 200ms shared buffer
                const long hns200Ms = 2_000_000;
                if (audioClient.Initialize(CoreAudioInterop.AUDCLNT_SHAREMODE_SHARED, 0, hns200Ms, 0, formatPtr, IntPtr.Zero) != 0)
                    return;

                if (audioClient.GetBufferSize(out uint bufferFrames) != 0 || bufferFrames == 0)
                    return;

                Guid iidRender = CoreAudioInterop.IID_IAudioRenderClient;
                if (audioClient.GetService(ref iidRender, out object renderObj) != 0 ||
                    renderObj is not CoreAudioInterop.IAudioRenderClient rc)
                    return;
                renderClient = rc;

                audioClient.Start();

                long totalFrames = (long)sampleRate * Math.Clamp(durationSeconds, 2, 20);
                long frameCursor = 0;
                float leftGain = channel == FindMyChannel.Right ? 0f : 1f;
                float rightGain = channel == FindMyChannel.Left ? 0f : 1f;

                while (!ct.IsCancellationRequested && frameCursor < totalFrames)
                {
                    if (audioClient.GetCurrentPadding(out uint padding) != 0) break;
                    uint available = bufferFrames > padding ? bufferFrames - padding : 0;
                    if (available < 128)
                    {
                        Thread.Sleep(12);
                        continue;
                    }

                    uint toWrite = (uint)Math.Min(available, totalFrames - frameCursor);
                    if (renderClient.GetBuffer(toWrite, out IntPtr dataPtr) != 0) break;

                    unsafe
                    {
                        if (isFloat && wfx.wBitsPerSample == 32)
                        {
                            float* dst = (float*)dataPtr;
                            for (uint i = 0; i < toWrite; i++)
                            {
                                float sample = SynthesizeFindMySample(frameCursor + i, sampleRate, totalFrames);
                                int baseIdx = (int)i * channels;
                                dst[baseIdx] = sample * leftGain;
                                if (channels > 1) dst[baseIdx + 1] = sample * rightGain;
                                for (int c = 2; c < channels; c++) dst[baseIdx + c] = 0f;
                            }
                        }
                        else if (wfx.wBitsPerSample == 16)
                        {
                            short* dst = (short*)dataPtr;
                            for (uint i = 0; i < toWrite; i++)
                            {
                                float sample = SynthesizeFindMySample(frameCursor + i, sampleRate, totalFrames);
                                int baseIdx = (int)i * channels;
                                dst[baseIdx] = (short)Math.Clamp(sample * leftGain * 32000f, -32767f, 32767f);
                                if (channels > 1) dst[baseIdx + 1] = (short)Math.Clamp(sample * rightGain * 32000f, -32767f, 32767f);
                                for (int c = 2; c < channels; c++) dst[baseIdx + c] = 0;
                            }
                        }
                    }

                    renderClient.ReleaseBuffer(toWrite, 0);
                    frameCursor += toWrite;
                }

                // Short drain so last chirp finishes cleanly
                if (!ct.IsCancellationRequested)
                    Thread.Sleep(140);
                audioClient.Stop();
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch { }
        finally
        {
            if (formatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(formatPtr);
            if (renderClient is not null) Marshal.ReleaseComObject(renderClient);
            if (audioClient is not null) Marshal.ReleaseComObject(audioClient);
            if (device is not null) Marshal.ReleaseComObject(device);
        }
    }

    private static float SynthesizeFindMySample(long frameIndex, int sampleRate, long totalFrames)
    {
        double t = (double)frameIndex / sampleRate;
        // Gently escalating Apple Find My locator ping: 3 crisp high-clarity chirps every 0.85s
        double cycle = t % 0.85;
        double ramp = 0.25 + 0.65 * Math.Min(1.0, (double)frameIndex / Math.Max(1.0, totalFrames * 0.55));

        double env = 0.0;
        double freq = 2960.0; // F#7 acoustic locator frequency
        if (cycle is >= 0.00 and < 0.09)
        {
            double u = cycle / 0.09;
            env = Math.Sin(Math.PI * u);
            freq = 2960.0;
        }
        else if (cycle is >= 0.13 and < 0.22)
        {
            double u = (cycle - 0.13) / 0.09;
            env = Math.Sin(Math.PI * u);
            freq = 3322.0; // G#7
        }
        else if (cycle is >= 0.26 and < 0.37)
        {
            double u = (cycle - 0.26) / 0.11;
            env = Math.Sin(Math.PI * u);
            freq = 3951.0; // B7
        }

        if (env <= 0.0001) return 0f;
        double wave = Math.Sin(2.0 * Math.PI * freq * t) * 0.78 +
                      Math.Sin(2.0 * Math.PI * (freq * 1.5) * t) * 0.22;
        return (float)(wave * env * ramp * 0.65);
    }

    public bool TryGetActiveEndpointName(Guid containerId, out string? friendlyName) =>
        TryGetActiveEndpointName(containerId, null, out friendlyName);

    public bool TryGetActiveEndpointName(Guid containerId, string? fallbackDeviceName, out string? friendlyName)
    {
        friendlyName = null;
        if (containerId == Guid.Empty && string.IsNullOrWhiteSpace(fallbackDeviceName)) return false;
        lock (_gate)
        {
            if (_enumerator is null) return false;
            var dev = containerId != Guid.Empty
                ? FindRenderEndpointByContainer(_enumerator, containerId, out friendlyName)
                : null;
            if (dev is null && !string.IsNullOrWhiteSpace(fallbackDeviceName))
            {
                dev = FindRenderEndpointByName(_enumerator, fallbackDeviceName, out friendlyName);
            }
            if (dev is not null)
            {
                Marshal.ReleaseComObject(dev);
                return true;
            }
            return false;
        }
    }

    private void RebindEndpointLocked()
    {
        DetachVolumeLocked();

        if (_enumerator is null || (_targetContainerId == Guid.Empty && string.IsNullOrWhiteSpace(_targetDeviceName)))
        {
            CurrentState = new VolumeState(0f, false, false, null);
            RaiseChanged(CurrentState);
            return;
        }

        string? name = null;
        var device = _targetContainerId != Guid.Empty
            ? FindRenderEndpointByContainer(_enumerator, _targetContainerId, out name)
            : null;
        if (device is null && !string.IsNullOrWhiteSpace(_targetDeviceName))
        {
            device = FindRenderEndpointByName(_enumerator, _targetDeviceName, out name);
        }
        if (device is null)
        {
            CurrentState = new VolumeState(0f, false, false, null);
            RaiseChanged(CurrentState);
            return;
        }

        try
        {
            Guid iid = AudioEndpointVolumeIid;
            int hr = device.Activate(ref iid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out object volObj);
            if (hr == 0 && volObj is CoreAudioInterop.IAudioEndpointVolume vol)
            {
                _activeVolume = vol;
                _activeEndpointName = name;
                _activeVolume.RegisterControlChangeNotify(this);
                _activeVolume.GetMasterVolumeLevelScalar(out float level);
                _activeVolume.GetMute(out bool muted);

                CurrentState = new VolumeState(Math.Clamp(level, 0f, 1f), muted, true, name);
                RaiseChanged(CurrentState);
            }
        }
        catch
        {
            DetachVolumeLocked();
            CurrentState = new VolumeState(0f, false, false, null);
            RaiseChanged(CurrentState);
        }
        finally
        {
            Marshal.ReleaseComObject(device);
        }
    }

    private static CoreAudioInterop.IMMDevice? FindRenderEndpointByContainer(
        CoreAudioInterop.IMMDeviceEnumerator enumerator,
        Guid targetContainerId,
        out string? friendlyName)
    {
        friendlyName = null;
        if (enumerator.EnumAudioEndpoints(CoreAudioInterop.EDataFlow.eRender, CoreAudioInterop.DEVICE_STATE_ACTIVE, out var collection) != 0)
            return null;

        try
        {
            collection.GetCount(out uint count);
            CoreAudioInterop.IMMDevice? fallbackMatch = null;
            string? fallbackName = null;

            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var dev) != 0)
                    continue;

                bool keep = false;
                try
                {
                    if (dev.OpenPropertyStore(CoreAudioInterop.STGM_READ, out var props) == 0)
                    {
                        try
                        {
                            Guid cid = CoreAudioInterop.ReadGuidProperty(props, CoreAudioInterop.PKEY_Device_ContainerId);
                            if (cid == targetContainerId)
                            {
                                string name = CoreAudioInterop.ReadStringProperty(props, CoreAudioInterop.PKEY_Device_FriendlyName);
                                // Prefer Stereo A2DP endpoint over Hands-Free AG Audio
                                bool isHandsFree = name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase);
                                if (!isHandsFree)
                                {
                                    if (fallbackMatch is not null)
                                        Marshal.ReleaseComObject(fallbackMatch);
                                    friendlyName = name;
                                    keep = true;
                                    return dev;
                                }
                                else if (fallbackMatch is null)
                                {
                                    fallbackMatch = dev;
                                    fallbackName = name;
                                    keep = true;
                                }
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(props);
                        }
                    }
                }
                finally
                {
                    if (!keep)
                        Marshal.ReleaseComObject(dev);
                }
            }

            friendlyName = fallbackName;
            return fallbackMatch;
        }
        finally
        {
            Marshal.ReleaseComObject(collection);
        }
    }

    private static CoreAudioInterop.IMMDevice? FindRenderEndpointByName(
        CoreAudioInterop.IMMDeviceEnumerator enumerator,
        string deviceName,
        out string? friendlyName)
    {
        friendlyName = null;
        if (enumerator.EnumAudioEndpoints(CoreAudioInterop.EDataFlow.eRender, CoreAudioInterop.DEVICE_STATE_ACTIVE, out var collection) != 0)
            return null;

        try
        {
            collection.GetCount(out uint count);
            CoreAudioInterop.IMMDevice? fallbackMatch = null;
            string? fallbackName = null;

            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var dev) != 0) continue;
                bool keep = false;
                try
                {
                    if (dev.OpenPropertyStore(CoreAudioInterop.STGM_READ, out var props) == 0)
                    {
                        try
                        {
                            string name = CoreAudioInterop.ReadStringProperty(props, CoreAudioInterop.PKEY_Device_FriendlyName);
                            if (!string.IsNullOrWhiteSpace(name) &&
                                name.Contains(deviceName, StringComparison.OrdinalIgnoreCase))
                            {
                                bool isHandsFree = name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase);
                                if (!isHandsFree)
                                {
                                    if (fallbackMatch is not null)
                                        Marshal.ReleaseComObject(fallbackMatch);
                                    friendlyName = name;
                                    keep = true;
                                    return dev;
                                }
                                else if (fallbackMatch is null)
                                {
                                    fallbackMatch = dev;
                                    fallbackName = name;
                                    keep = true;
                                }
                            }
                        }
                        finally { Marshal.ReleaseComObject(props); }
                    }
                }
                finally
                {
                    if (!keep) Marshal.ReleaseComObject(dev);
                }
            }

            friendlyName = fallbackName;
            return fallbackMatch;
        }
        finally
        {
            Marshal.ReleaseComObject(collection);
        }
    }

    private void DetachVolumeLocked()
    {
        if (_activeVolume is null) return;
        try
        {
            _activeVolume.UnregisterControlChangeNotify(this);
            Marshal.ReleaseComObject(_activeVolume);
        }
        catch { }
        _activeVolume = null;
        _activeEndpointName = null;
    }

    int CoreAudioInterop.IAudioEndpointVolumeCallback.OnNotify(IntPtr pNotifyData)
    {
        if (pNotifyData == IntPtr.Zero) return 0;
        var data = Marshal.PtrToStructure<CoreAudioInterop.AUDIO_VOLUME_NOTIFICATION_DATA>(pNotifyData);
        var state = new VolumeState(Math.Clamp(data.fMasterVolume, 0f, 1f), data.bMuted, true, _activeEndpointName);
        CurrentState = state;
        RaiseChanged(state);
        return 0;
    }

    void CoreAudioInterop.IMMNotificationClient.OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState)
    {
        lock (_gate) RebindEndpointLocked();
        EndpointTopologyChanged?.Invoke(this, EventArgs.Empty);
    }

    void CoreAudioInterop.IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId)
    {
        lock (_gate) RebindEndpointLocked();
        EndpointTopologyChanged?.Invoke(this, EventArgs.Empty);
    }

    void CoreAudioInterop.IMMNotificationClient.OnDeviceRemoved(string pwstrDeviceId)
    {
        lock (_gate) RebindEndpointLocked();
        EndpointTopologyChanged?.Invoke(this, EventArgs.Empty);
    }

    void CoreAudioInterop.IMMNotificationClient.OnDefaultDeviceChanged(CoreAudioInterop.EDataFlow flow, CoreAudioInterop.ERole role, string pwstrDefaultDeviceId)
    {
        // Do not change volume target on unrelated speaker changes
    }

    void CoreAudioInterop.IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, CoreAudioInterop.PROPERTYKEY key) { }

    private void RaiseChanged(VolumeState state) => VolumeChanged?.Invoke(this, state);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_gate)
        {
            DetachVolumeLocked();
            if (_enumerator is not null)
            {
                try
                {
                    _enumerator.UnregisterEndpointNotificationCallback(this);
                    Marshal.ReleaseComObject(_enumerator);
                }
                catch { }
                _enumerator = null;
            }
        }
    }
}

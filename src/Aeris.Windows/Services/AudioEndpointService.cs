using System.Runtime.InteropServices;
using Aeris.Windows.Interop;

namespace Aeris.Windows.Services;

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
    private bool _disposed;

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

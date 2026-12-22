using System.Runtime.InteropServices;
using Aeris.Windows.Interop;

namespace Aeris.Windows.Services;

public enum FindMyChannel
{
    Both = 0,
    Left = 1,
    Right = 2
}

public sealed record VolumeState(float Level, bool IsMuted, bool IsAvailable, string? EndpointName, string? EndpointId = null);

public sealed record VolumeNotificationEventArgs(
    string EndpointId,
    float Level,
    bool IsMuted,
    Guid EventContext,
    bool IsConversationDuckContext);

/// <summary>
/// Controls volume strictly on the connected AirPods render endpoint matched by
/// PKEY_Device_ContainerId so external desktop speakers are never modified.
/// </summary>
public sealed class AudioEndpointService :
    CoreAudioInterop.IMMNotificationClient,
    CoreAudioInterop.IAudioEndpointVolumeCallback,
    CoreAudioInterop.IAudioSessionNotification,
    IDisposable
{
    private static readonly Guid AudioEndpointVolumeIid = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Guid AerisVolumeContext = new("C8E51A12-7E91-4B3C-9E3A-1D02F870B521");
    public static readonly Guid AerisConversationDuckContext = new("D7A42F9B-3C14-4A66-B8E1-6A9C30E4D2F5");

    private CoreAudioInterop.IMMDeviceEnumerator? _enumerator;
    private CoreAudioInterop.IAudioEndpointVolume? _activeVolume;
    private CoreAudioInterop.IAudioSessionManager2? _activeSessionManager;
    private Guid _targetContainerId;
    private string? _targetDeviceName;
    private string? _activeEndpointName;
    private string? _activeEndpointId;
    private float _stereoBalance;
    private readonly object _gate = new();
    private CancellationTokenSource? _findMyCts;
    private bool _disposed;

    public bool IsFindMyPlaying => _findMyCts is { IsCancellationRequested: false };
    public string? ActiveEndpointId { get { lock (_gate) return _activeEndpointId; } }
    public string? ActiveEndpointName { get { lock (_gate) return _activeEndpointName; } }

    public event EventHandler<VolumeState>? VolumeChanged;
    public event EventHandler<VolumeNotificationEventArgs>? VolumeNotificationReceived;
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

    public bool TryGetVolumeForEndpoint(string endpointId, out float level, out bool isMuted)
    {
        level = 0f;
        isMuted = false;
        if (string.IsNullOrWhiteSpace(endpointId)) return false;

        lock (_gate)
        {
            if (_activeVolume is not null &&
                string.Equals(_activeEndpointId, endpointId, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    int hr1 = _activeVolume.GetMasterVolumeLevelScalar(out level);
                    int hr2 = _activeVolume.GetMute(out isMuted);
                    level = Math.Clamp(level, 0f, 1f);
                    return hr1 == 0 && hr2 == 0;
                }
                catch
                {
                    return false;
                }
            }

            if (_enumerator is null) return false;
            if (_enumerator.GetDevice(endpointId, out var dev) != 0 || dev is null)
                return false;

            try
            {
                if (dev.GetState(out uint state) != 0 || state != CoreAudioInterop.DEVICE_STATE_ACTIVE)
                    return false;
                Guid iid = AudioEndpointVolumeIid;
                if (dev.Activate(ref iid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out object volObj) != 0 ||
                    volObj is not CoreAudioInterop.IAudioEndpointVolume vol)
                    return false;
                try
                {
                    int hr1 = vol.GetMasterVolumeLevelScalar(out level);
                    int hr2 = vol.GetMute(out isMuted);
                    level = Math.Clamp(level, 0f, 1f);
                    return hr1 == 0 && hr2 == 0;
                }
                finally
                {
                    Marshal.ReleaseComObject(vol);
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                Marshal.ReleaseComObject(dev);
            }
        }
    }

    public bool TrySetVolumeForEndpoint(string endpointId, float level01, bool asConversationDuck, out string result)
    {
        result = "no-endpoint";
        if (string.IsNullOrWhiteSpace(endpointId)) return false;

        float clamped = Math.Clamp(level01, 0f, 1f);
        Guid ctx = asConversationDuck ? AerisConversationDuckContext : AerisVolumeContext;

        lock (_gate)
        {
            if (_activeVolume is not null &&
                string.Equals(_activeEndpointId, endpointId, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if (_activeVolume.GetMute(out bool muted) == 0 && muted)
                    {
                        result = "skipped-muted";
                        return false;
                    }
                    int hr = _activeVolume.SetMasterVolumeLevelScalar(clamped, ref ctx);
                    if (hr == 0)
                    {
                        CurrentState = CurrentState with { Level = clamped };
                        result = $"ok:{clamped:0.00}";
                        return true;
                    }
                    result = $"hr:0x{hr:X8}";
                    return false;
                }
                catch (Exception ex)
                {
                    result = $"err:{ex.GetType().Name}";
                    return false;
                }
            }

            // Fallback strictly for restoring a PREVIOUSLY bound AirPods endpoint that is still active by exact ID
            if (_enumerator is null) return false;
            if (_enumerator.GetDevice(endpointId, out var dev) != 0 || dev is null)
            {
                result = "endpoint-gone";
                return false;
            }

            try
            {
                if (dev.GetState(out uint state) != 0 || state != CoreAudioInterop.DEVICE_STATE_ACTIVE)
                {
                    result = "endpoint-inactive";
                    return false;
                }
                Guid iid = AudioEndpointVolumeIid;
                if (dev.Activate(ref iid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out object volObj) != 0 ||
                    volObj is not CoreAudioInterop.IAudioEndpointVolume vol)
                {
                    result = "activate-failed";
                    return false;
                }
                try
                {
                    if (vol.GetMute(out bool muted) == 0 && muted)
                    {
                        result = "skipped-muted";
                        return false;
                    }
                    int hr = vol.SetMasterVolumeLevelScalar(clamped, ref ctx);
                    result = hr == 0 ? $"ok-by-id:{clamped:0.00}" : $"hr:0x{hr:X8}";
                    return hr == 0;
                }
                finally
                {
                    Marshal.ReleaseComObject(vol);
                }
            }
            catch (Exception ex)
            {
                result = $"err:{ex.GetType().Name}";
                return false;
            }
            finally
            {
                Marshal.ReleaseComObject(dev);
            }
        }
    }

    /// <summary>
    /// Detects whether any Windows audio capture device currently has an ACTIVE recording/voice session
    /// (ignoring inactive background apps such as an idle open Discord window).
    /// </summary>
    public bool HasActiveVoiceCaptureSession()
    {
        lock (_gate)
        {
            if (_enumerator is null) return false;
            if (_enumerator.EnumAudioEndpoints(CoreAudioInterop.EDataFlow.eCapture, CoreAudioInterop.DEVICE_STATE_ACTIVE, out var collection) != 0 ||
                collection is null)
                return false;

            try
            {
                collection.GetCount(out uint count);
                for (uint i = 0; i < count; i++)
                {
                    if (collection.Item(i, out var dev) != 0 || dev is null) continue;
                    try
                    {
                        Guid smIid = CoreAudioInterop.IID_IAudioSessionManager2;
                        if (dev.Activate(ref smIid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out object smObj) != 0 ||
                            smObj is not CoreAudioInterop.IAudioSessionManager2 sm)
                            continue;
                        try
                        {
                            if (sm.GetSessionEnumerator(out var sessEnum) != 0 || sessEnum is null)
                                continue;
                            try
                            {
                                sessEnum.GetCount(out int sc);
                                for (int s = 0; s < sc; s++)
                                {
                                    if (sessEnum.GetSession(s, out var ctrl) != 0 || ctrl is null) continue;
                                    try
                                    {
                                        if (ctrl.GetState(out int st) == 0 && st == CoreAudioInterop.AudioSessionStateActive)
                                        {
                                            // Ignore our own process if Aeris runs a local voice test
                                            if (ctrl is CoreAudioInterop.IAudioSessionControl2 c2 &&
                                                c2.GetProcessId(out uint pid) == 0 &&
                                                pid == (uint)Environment.ProcessId)
                                            {
                                                continue;
                                            }
                                            return true;
                                        }
                                    }
                                    finally
                                    {
                                        Marshal.ReleaseComObject(ctrl);
                                    }
                                }
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(sessEnum);
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(sm);
                        }
                    }
                    catch { }
                    finally
                    {
                        Marshal.ReleaseComObject(dev);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(collection);
            }
            return false;
        }
    }

    public bool IsDefaultConsoleRenderEndpoint(Guid containerId, string? fallbackDeviceName)
    {
        if (containerId == Guid.Empty && string.IsNullOrWhiteSpace(fallbackDeviceName))
            return false;

        lock (_gate)
        {
            if (_enumerator is null) return false;
            if (_enumerator.GetDefaultAudioEndpoint(CoreAudioInterop.EDataFlow.eRender, CoreAudioInterop.ERole.eConsole, out var dev) != 0 ||
                dev is null)
                return false;

            try
            {
                if (dev.OpenPropertyStore(CoreAudioInterop.STGM_READ, out var props) != 0 || props is null)
                    return false;
                try
                {
                    Guid cid = CoreAudioInterop.ReadGuidProperty(props, CoreAudioInterop.PKEY_Device_ContainerId);
                    if (containerId != Guid.Empty && cid == containerId)
                        return true;
                    string name = CoreAudioInterop.ReadStringProperty(props, CoreAudioInterop.PKEY_Device_FriendlyName);
                    return !string.IsNullOrWhiteSpace(fallbackDeviceName) &&
                           !string.IsNullOrWhiteSpace(name) &&
                           name.Contains(fallbackDeviceName, StringComparison.OrdinalIgnoreCase);
                }
                finally
                {
                    Marshal.ReleaseComObject(props);
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                Marshal.ReleaseComObject(dev);
            }
        }
    }

    /// <summary>
    /// Creates a same-apartment local IAudioSessionManager2 + IAudioSessionEnumerator for the currently bound
    /// AirPods render endpoint so callers on BOTH WPF STA and background MTA threads never hit COM E_NOINTERFACE
    /// cross-apartment marshaling errors on IAudioSessionEnumerator.
    /// </summary>
    private void WithLocalSessionEnumerator(Action<CoreAudioInterop.IAudioSessionEnumerator> action)
    {
        string? endpointId;
        lock (_gate)
        {
            endpointId = _activeEndpointId;
        }
        if (string.IsNullOrWhiteSpace(endpointId)) return;

        CoreAudioInterop.IMMDeviceEnumerator? enumerator = null;
        CoreAudioInterop.IMMDevice? dev = null;
        CoreAudioInterop.IAudioSessionManager2? sm = null;
        CoreAudioInterop.IAudioSessionEnumerator? sessEnum = null;
        try
        {
            enumerator = (CoreAudioInterop.IMMDeviceEnumerator)new CoreAudioInterop.MMDeviceEnumeratorComObject();
            if (enumerator.GetDevice(endpointId, out dev) != 0 || dev is null)
                return;

            Guid smIid = CoreAudioInterop.IID_IAudioSessionManager2;
            if (dev.Activate(ref smIid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out object smObj) != 0 ||
                smObj is not CoreAudioInterop.IAudioSessionManager2 manager)
                return;
            sm = manager;

            if (sm.GetSessionEnumerator(out sessEnum) != 0 || sessEnum is null)
                return;

            action(sessEnum);
        }
        catch
        {
            // Ignore transient Core Audio / COM topology errors cleanly
        }
        finally
        {
            if (sessEnum is not null) try { Marshal.ReleaseComObject(sessEnum); } catch { }
            if (sm is not null) try { Marshal.ReleaseComObject(sm); } catch { }
            if (dev is not null) try { Marshal.ReleaseComObject(dev); } catch { }
            if (enumerator is not null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
    }

    /// <summary>
    /// Enumerates and groups Core Audio render sessions on the currently bound AirPods endpoint (A02/A03/A13).
    /// </summary>
    public IReadOnlyList<Aeris.Core.Services.AppAudioSessionGroup> EnumerateAppSessionGroups()
    {
        var grouped = new Dictionary<string, (string Display, float Vol, bool Muted, bool Active, int Count)>(StringComparer.OrdinalIgnoreCase);

        WithLocalSessionEnumerator(sessEnum =>
        {
            if (sessEnum.GetCount(out int count) != 0) return;
            for (int i = 0; i < count; i++)
            {
                if (sessEnum.GetSession(i, out var ctrl) != 0 || ctrl is null) continue;
                try
                {
                    if (ctrl.GetState(out int state) != 0 || state == CoreAudioInterop.AudioSessionStateExpired)
                        continue;
                    bool isActive = state == CoreAudioInterop.AudioSessionStateActive;
                    uint pid = 0;
                    string display = string.Empty;
                    if (ctrl is CoreAudioInterop.IAudioSessionControl2 c2)
                    {
                        if (c2.IsSystemSoundsSession() == 0) continue;
                        c2.GetProcessId(out pid);
                    }
                    string appId = AudioSessionController.ResolveProcessNameSafe(pid);
                    try { ctrl.GetDisplayName(out display); } catch { }
                    if (string.IsNullOrWhiteSpace(display) || display.StartsWith("@", StringComparison.Ordinal))
                        display = appId;

                    float vol = 1f;
                    bool muted = false;
                    if (ctrl is CoreAudioInterop.ISimpleAudioVolume simple)
                    {
                        simple.GetMasterVolume(out vol);
                        simple.GetMute(out muted);
                    }

                    if (grouped.TryGetValue(appId, out var prev))
                    {
                        grouped[appId] = (
                            prev.Display,
                            isActive ? vol : prev.Vol,
                            prev.Muted && muted,
                            prev.Active || isActive,
                            prev.Count + 1);
                    }
                    else
                    {
                        grouped[appId] = (display, Math.Clamp(vol, 0f, 1f), muted, isActive, 1);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(ctrl);
                }
            }
        });

        return grouped.Select(kv => new Aeris.Core.Services.AppAudioSessionGroup(
            kv.Key,
            kv.Value.Display,
            kv.Value.Vol,
            kv.Value.Muted,
            kv.Value.Active,
            kv.Value.Count,
            Aeris.Core.Services.AppSessionClassifier.IsMusicApp(kv.Key),
            Aeris.Core.Services.AppSessionClassifier.IsCommunicationApp(kv.Key)))
            .OrderByDescending(g => g.IsActive)
            .ThenBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool SetAppSessionVolume(string appId, float volume01, Guid eventContext)
    {
        if (string.IsNullOrWhiteSpace(appId)) return false;
        float clamped = Math.Clamp(volume01, 0f, 1f);
        bool any = false;

        WithLocalSessionEnumerator(sessEnum =>
        {
            if (sessEnum.GetCount(out int count) != 0) return;
            for (int i = 0; i < count; i++)
            {
                if (sessEnum.GetSession(i, out var ctrl) != 0 || ctrl is null) continue;
                try
                {
                    if (ctrl is CoreAudioInterop.IAudioSessionControl2 c2 &&
                        c2.GetProcessId(out uint pid) == 0 &&
                        string.Equals(AudioSessionController.ResolveProcessNameSafe(pid), appId, StringComparison.OrdinalIgnoreCase) &&
                        ctrl is CoreAudioInterop.ISimpleAudioVolume simple)
                    {
                        Guid ctx = eventContext;
                        if (simple.SetMasterVolume(clamped, ref ctx) == 0)
                            any = true;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(ctrl);
                }
            }
        });

        return any;
    }

    public bool SetAppSessionMute(string appId, bool muted, Guid eventContext)
    {
        if (string.IsNullOrWhiteSpace(appId)) return false;
        bool any = false;

        WithLocalSessionEnumerator(sessEnum =>
        {
            if (sessEnum.GetCount(out int count) != 0) return;
            for (int i = 0; i < count; i++)
            {
                if (sessEnum.GetSession(i, out var ctrl) != 0 || ctrl is null) continue;
                try
                {
                    if (ctrl is CoreAudioInterop.IAudioSessionControl2 c2 &&
                        c2.GetProcessId(out uint pid) == 0 &&
                        string.Equals(AudioSessionController.ResolveProcessNameSafe(pid), appId, StringComparison.OrdinalIgnoreCase) &&
                        ctrl is CoreAudioInterop.ISimpleAudioVolume simple)
                    {
                        Guid ctx = eventContext;
                        if (simple.SetMute(muted, ref ctx) == 0)
                            any = true;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(ctrl);
                }
            }
        });

        return any;
    }

    public (string? Id, string? Name) GetDefaultConsoleRenderEndpointInfo()
    {
        lock (_gate)
        {
            if (_enumerator is null) return (null, null);
            if (_enumerator.GetDefaultAudioEndpoint(CoreAudioInterop.EDataFlow.eRender, CoreAudioInterop.ERole.eConsole, out var dev) != 0 ||
                dev is null)
                return (null, null);
            try
            {
                dev.GetId(out string id);
                string name = string.Empty;
                if (dev.OpenPropertyStore(CoreAudioInterop.STGM_READ, out var props) == 0 && props is not null)
                {
                    try { name = CoreAudioInterop.ReadStringProperty(props, CoreAudioInterop.PKEY_Device_FriendlyName); }
                    finally { Marshal.ReleaseComObject(props); }
                }
                return (id, name);
            }
            catch { return (null, null); }
            finally { Marshal.ReleaseComObject(dev); }
        }
    }

    public static void OpenWindowsSoundSettings()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:sound") { UseShellExecute = true });
        }
        catch { }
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
            return _stereoBalance;
        }
    }

    /// <summary>
    /// Sets Left-Right stereo audio balance on the connected AirPods endpoint (-1.0 = Left, 0.0 = Center, +1.0 = Right).
    /// Applies per-channel gain through WASAPI IChannelAudioVolume across all active & newly created audio sessions
    /// on the AirPods render endpoint — works reliably on Bluetooth A2DP Absolute Volume headsets where hardware
    /// IAudioEndpointVolume only exposes a single master volume channel!
    /// </summary>
    public bool SetStereoBalance(float balance)
    {
        float b = Math.Clamp(balance, -1f, 1f);
        lock (_gate)
        {
            _stereoBalance = b;
            bool applied = ApplySessionBalanceLocked(b);

            // Also ensure hardware endpoint channels stay balanced with master volume so there's no double-attenuation
            if (!applied && _activeVolume is not null)
            {
                try
                {
                    if (_activeVolume.GetChannelCount(out uint ch) == 0 && ch >= 2)
                    {
                        _activeVolume.GetMasterVolumeLevelScalar(out float master);
                        float ceiling = Math.Clamp(master, 0.05f, 1f);
                        float leftScalar = b > 0f ? ceiling * (1f - b) : ceiling;
                        float rightScalar = b < 0f ? ceiling * (1f + b) : ceiling;
                        Guid ctx = AerisVolumeContext;
                        _activeVolume.SetChannelVolumeLevelScalar(0, Math.Clamp(leftScalar, 0f, 1f), ref ctx);
                        _activeVolume.SetChannelVolumeLevelScalar(1, Math.Clamp(rightScalar, 0f, 1f), ref ctx);
                        applied = true;
                    }
                }
                catch { }
            }

            return applied;
        }
    }

    private bool ApplySessionBalanceLocked(float balance)
    {
        float leftGain = balance > 0f ? Math.Clamp(1f - balance, 0f, 1f) : 1f;
        float rightGain = balance < 0f ? Math.Clamp(1f + balance, 0f, 1f) : 1f;
        Guid ctx = AerisVolumeContext;
        bool anyApplied = false;
        int seenCount = -1;

        WithLocalSessionEnumerator(enumerator =>
        {
            if (enumerator.GetCount(out int count) != 0)
                return;
            seenCount = count;
            for (int i = 0; i < count; i++)
            {
                if (enumerator.GetSession(i, out var session) != 0 || session is null)
                    continue;
                try
                {
                    if (ApplyBalanceToSessionControl(session, leftGain, rightGain, ref ctx))
                        anyApplied = true;
                }
                finally
                {
                    Marshal.ReleaseComObject(session);
                }
            }
        });

        return anyApplied || seenCount == 0;
    }

    private static bool ApplyBalanceToSessionControl(
        CoreAudioInterop.IAudioSessionControl session,
        float leftGain,
        float rightGain,
        ref Guid ctx)
    {
        try
        {
            if (session is CoreAudioInterop.IChannelAudioVolume chVol)
            {
                if (chVol.GetChannelCount(out uint chCount) == 0 && chCount >= 2)
                {
                    float[] gains = new float[chCount];
                    gains[0] = leftGain;
                    gains[1] = rightGain;
                    for (uint c = 2; c < chCount; c++)
                        gains[c] = MathF.Max(leftGain, rightGain);
                    return chVol.SetAllVolumes(chCount, gains, ref ctx) == 0;
                }
            }
        }
        catch { }
        return false;
    }

    int CoreAudioInterop.IAudioSessionNotification.OnSessionCreated(CoreAudioInterop.IAudioSessionControl newSession)
    {
        if (newSession is null) return 0;
        try
        {
            float b;
            lock (_gate) b = _stereoBalance;
            if (MathF.Abs(b) >= 0.005f)
            {
                float leftGain = b > 0f ? Math.Clamp(1f - b, 0f, 1f) : 1f;
                float rightGain = b < 0f ? Math.Clamp(1f + b, 0f, 1f) : 1f;
                Guid ctx = AerisVolumeContext;
                ApplyBalanceToSessionControl(newSession, leftGain, rightGain, ref ctx);
            }
        }
        catch { }
        return 0;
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
            string? endpointId = null;
            try { device.GetId(out endpointId); } catch { }

            Guid iid = AudioEndpointVolumeIid;
            int hr = device.Activate(ref iid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out object volObj);
            if (hr == 0 && volObj is CoreAudioInterop.IAudioEndpointVolume vol)
            {
                _activeVolume = vol;
                _activeEndpointName = name;
                _activeEndpointId = endpointId;
                _activeVolume.RegisterControlChangeNotify(this);
                _activeVolume.GetMasterVolumeLevelScalar(out float level);
                _activeVolume.GetMute(out bool muted);

                CurrentState = new VolumeState(Math.Clamp(level, 0f, 1f), muted, true, name, endpointId);
                RaiseChanged(CurrentState);
            }

            // Also activate IAudioSessionManager2 for reliable per-channel stereo balance (works on A2DP Bluetooth!)
            try
            {
                Guid smIid = CoreAudioInterop.IID_IAudioSessionManager2;
                if (device.Activate(ref smIid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out object smObj) == 0 &&
                    smObj is CoreAudioInterop.IAudioSessionManager2 sm)
                {
                    _activeSessionManager = sm;
                    _activeSessionManager.RegisterSessionNotification(this);
                    if (MathF.Abs(_stereoBalance) >= 0.005f)
                        ApplySessionBalanceLocked(_stereoBalance);
                }
            }
            catch { }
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
        if (_activeSessionManager is not null)
        {
            try
            {
                _activeSessionManager.UnregisterSessionNotification(this);
                Marshal.ReleaseComObject(_activeSessionManager);
            }
            catch { }
            _activeSessionManager = null;
        }
        if (_activeVolume is null) return;
        try
        {
            _activeVolume.UnregisterControlChangeNotify(this);
            Marshal.ReleaseComObject(_activeVolume);
        }
        catch { }
        _activeVolume = null;
        _activeEndpointName = null;
        _activeEndpointId = null;
    }

    int CoreAudioInterop.IAudioEndpointVolumeCallback.OnNotify(IntPtr pNotifyData)
    {
        if (pNotifyData == IntPtr.Zero) return 0;
        var data = Marshal.PtrToStructure<CoreAudioInterop.AUDIO_VOLUME_NOTIFICATION_DATA>(pNotifyData);
        string? epId;
        string? epName;
        lock (_gate)
        {
            epId = _activeEndpointId;
            epName = _activeEndpointName;
        }
        float level = Math.Clamp(data.fMasterVolume, 0f, 1f);
        var state = new VolumeState(level, data.bMuted, true, epName, epId);
        CurrentState = state;
        RaiseChanged(state);

        if (!string.IsNullOrWhiteSpace(epId))
        {
            bool isDuckCtx = data.guidEventContext == AerisConversationDuckContext;
            VolumeNotificationReceived?.Invoke(
                this,
                new VolumeNotificationEventArgs(epId, level, data.bMuted, data.guidEventContext, isDuckCtx));
        }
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
        StopFindMyChime();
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

using System.Runtime.InteropServices;
using Aeris.Core.Models;
using Aeris.Windows.Interop;

namespace Aeris.Windows.Services;

public sealed record CaptureDeviceSummary(
    string DeviceId,
    string FriendlyName,
    Guid ContainerId,
    bool IsHandsFree,
    bool IsAerisVirtualMic,
    bool IsDefaultCommunications);

public sealed record MicRouteDecision(
    MicRoutingMode RequestedMode,
    string EffectiveRouteLabel,
    bool AllowStereoMicStream,
    bool AllowHdVoiceLink,
    bool AllowWindowsHandsFree,
    bool HandsFreeCurrentlyRecording,
    string? ActiveExternalMicId,
    string? WarningReason);

/// <summary>
/// Manages microphone routing, Hands-Free conflict prevention, and external microphone selection (W12).
/// Guarantees that two AirPods microphone paths (Windows Hands-Free HFP and Aeris 0x58/Virtual Mic)
/// never compete simultaneously.
/// </summary>
public sealed class MicRoutingService
{
    public IReadOnlyList<CaptureDeviceSummary> EnumerateCaptureDevices()
    {
        var list = new List<CaptureDeviceSummary>();
        CoreAudioInterop.IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (CoreAudioInterop.IMMDeviceEnumerator)new CoreAudioInterop.MMDeviceEnumeratorComObject();
            string? defaultCommId = null;
            if (enumerator.GetDefaultAudioEndpoint(CoreAudioInterop.EDataFlow.eCapture, CoreAudioInterop.ERole.eCommunications, out var defDev) == 0 && defDev is not null)
            {
                try { defDev.GetId(out defaultCommId); }
                finally { Marshal.ReleaseComObject(defDev); }
            }

            if (enumerator.EnumAudioEndpoints(CoreAudioInterop.EDataFlow.eCapture, CoreAudioInterop.DEVICE_STATE_ACTIVE, out var col) != 0)
                return list;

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
                        Guid cid = Guid.Empty;
                        if (dev.OpenPropertyStore(CoreAudioInterop.STGM_READ, out var props) == 0)
                        {
                            try
                            {
                                name = CoreAudioInterop.ReadStringProperty(props, CoreAudioInterop.PKEY_Device_FriendlyName);
                                cid = CoreAudioInterop.ReadGuidProperty(props, CoreAudioInterop.PKEY_Device_ContainerId);
                            }
                            finally { Marshal.ReleaseComObject(props); }
                        }

                        bool isHfp = name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase);
                        bool isVirtual = name.Contains("A2DP,", StringComparison.OrdinalIgnoreCase) ||
                                         name.Contains("HD,", StringComparison.OrdinalIgnoreCase) ||
                                         name.Contains("Aeris", StringComparison.OrdinalIgnoreCase);

                        list.Add(new CaptureDeviceSummary(
                            id ?? string.Empty,
                            string.IsNullOrWhiteSpace(name) ? (id ?? "Microphone") : name,
                            cid,
                            isHfp,
                            isVirtual,
                            string.Equals(id, defaultCommId, StringComparison.OrdinalIgnoreCase)));
                    }
                    finally { Marshal.ReleaseComObject(dev); }
                }
            }
            finally { Marshal.ReleaseComObject(col); }
        }
        catch
        {
            // Core Audio unavailable
        }
        finally
        {
            if (enumerator is not null)
                try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
        return list;
    }

    /// <summary>
    /// Checks whether any Windows app is actively capturing from the AirPods Hands-Free microphone endpoint.
    /// Critical W12 guard: starting 0x58 stereo mic while Hands-Free is recording causes Bluetooth ACL dropouts.
    /// </summary>
    public bool IsHandsFreeMicRecording(Guid airPodsContainerId, string? airPodsFriendlyName)
    {
        if (airPodsContainerId == Guid.Empty && string.IsNullOrWhiteSpace(airPodsFriendlyName))
            return false;

        CoreAudioInterop.IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (CoreAudioInterop.IMMDeviceEnumerator)new CoreAudioInterop.MMDeviceEnumeratorComObject();
            if (enumerator.EnumAudioEndpoints(CoreAudioInterop.EDataFlow.eCapture, CoreAudioInterop.DEVICE_STATE_ACTIVE, out var col) != 0)
                return false;

            try
            {
                col.GetCount(out uint count);
                for (uint i = 0; i < count; i++)
                {
                    if (col.Item(i, out var dev) != 0) continue;
                    try
                    {
                        bool isTargetHfp = false;
                        if (dev.OpenPropertyStore(CoreAudioInterop.STGM_READ, out var props) == 0)
                        {
                            try
                            {
                                Guid cid = CoreAudioInterop.ReadGuidProperty(props, CoreAudioInterop.PKEY_Device_ContainerId);
                                string name = CoreAudioInterop.ReadStringProperty(props, CoreAudioInterop.PKEY_Device_FriendlyName);
                                bool matchesDevice = (airPodsContainerId != Guid.Empty && cid == airPodsContainerId) ||
                                    (!string.IsNullOrWhiteSpace(airPodsFriendlyName) && name.Contains(airPodsFriendlyName, StringComparison.OrdinalIgnoreCase));
                                isTargetHfp = matchesDevice && name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase);
                            }
                            finally { Marshal.ReleaseComObject(props); }
                        }

                        if (!isTargetHfp) continue;

                        Guid iid = CoreAudioInterop.IID_IAudioSessionManager2;
                        if (dev.Activate(ref iid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out var mgrObj) == 0 &&
                            mgrObj is CoreAudioInterop.IAudioSessionManager2 mgr)
                        {
                            try
                            {
                                if (mgr.GetSessionEnumerator(out var sessEnum) == 0 && sessEnum is not null)
                                {
                                    try
                                    {
                                        sessEnum.GetCount(out int sc);
                                        for (int s = 0; s < sc; s++)
                                        {
                                            if (sessEnum.GetSession(s, out var ctrl) != 0 || ctrl is null) continue;
                                            try
                                            {
                                                if (ctrl.GetState(out int state) == 0 && state == CoreAudioInterop.AudioSessionStateActive)
                                                    return true;
                                            }
                                            finally { Marshal.ReleaseComObject(ctrl); }
                                        }
                                    }
                                    finally { Marshal.ReleaseComObject(sessEnum); }
                                }
                            }
                            finally { Marshal.ReleaseComObject(mgr); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(dev); }
                }
            }
            finally { Marshal.ReleaseComObject(col); }
        }
        catch
        {
            return false;
        }
        finally
        {
            if (enumerator is not null)
                try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
        return false;
    }

    /// <summary>
    /// Pure deterministic routing policy resolver (unit-testable without live audio hardware).
    /// </summary>
    public static MicRouteDecision ResolvePolicy(
        PairProfileSettings pair,
        bool modelSupportsStereoMic,
        bool handsFreeRecordingNow,
        bool virtualMicAvailable,
        IReadOnlyList<CaptureDeviceSummary> captureDevices)
    {
        if (pair.MicRoutingMode == MicRoutingMode.ExternalMic)
        {
            var ext = captureDevices.FirstOrDefault(d =>
                !string.IsNullOrWhiteSpace(pair.ExternalMicDeviceId) &&
                string.Equals(d.DeviceId, pair.ExternalMicDeviceId, StringComparison.OrdinalIgnoreCase));
            string label = ext is not null ? $"External: {ext.FriendlyName}" : "External Mic (disconnected)";
            return new MicRouteDecision(
                pair.MicRoutingMode,
                label,
                AllowStereoMicStream: false,
                AllowHdVoiceLink: false,
                AllowWindowsHandsFree: !pair.DisableWindowsHandsFree,
                HandsFreeCurrentlyRecording: handsFreeRecordingNow,
                ActiveExternalMicId: ext?.DeviceId,
                WarningReason: ext is null ? "Selected external microphone is currently unavailable." : null);
        }

        if (pair.MicRoutingMode == MicRoutingMode.HandsFreeNative)
        {
            return new MicRouteDecision(
                pair.MicRoutingMode,
                "Windows Hands-Free (HFP)",
                AllowStereoMicStream: false,
                AllowHdVoiceLink: false,
                AllowWindowsHandsFree: true,
                HandsFreeCurrentlyRecording: handsFreeRecordingNow,
                ActiveExternalMicId: null,
                WarningReason: pair.DisableWindowsHandsFree ? "Hands-Free disabled in pair profile; re-enable to use native HFP." : null);
        }

        // VirtualMicExperimental or Auto
        if (handsFreeRecordingNow && !pair.DisableWindowsHandsFree)
        {
            // Never compete with an active Hands-Free capture session!
            return new MicRouteDecision(
                pair.MicRoutingMode,
                "Windows Hands-Free (Active)",
                AllowStereoMicStream: false,
                AllowHdVoiceLink: false,
                AllowWindowsHandsFree: true,
                HandsFreeCurrentlyRecording: true,
                ActiveExternalMicId: null,
                WarningReason: "Hands-Free mic is active in Windows; 0x58 stereo stream paused to avoid Bluetooth conflict.");
        }

        if (pair.HdVoiceExperimentalEnabled && pair.DisableWindowsHandsFree)
        {
            return new MicRouteDecision(
                pair.MicRoutingMode,
                "Experimental HD Voice (eSCO)",
                AllowStereoMicStream: false,
                AllowHdVoiceLink: true,
                AllowWindowsHandsFree: false,
                HandsFreeCurrentlyRecording: false,
                ActiveExternalMicId: null,
                WarningReason: virtualMicAvailable ? null : "Virtual USB mic device not attached (requires dedicated VID/PID or experimental opt-in).");
        }

        if (modelSupportsStereoMic && (pair.MicRoutingMode == MicRoutingMode.VirtualMicExperimental || pair.VirtualMicExperimentalOptIn))
        {
            return new MicRouteDecision(
                pair.MicRoutingMode,
                virtualMicAvailable ? "Aeris A2DP Virtual Mic (48 kHz)" : "A2DP 0x58 Stream (Virtual USB not opted-in)",
                AllowStereoMicStream: true,
                AllowHdVoiceLink: false,
                AllowWindowsHandsFree: !pair.DisableWindowsHandsFree,
                HandsFreeCurrentlyRecording: false,
                ActiveExternalMicId: null,
                WarningReason: virtualMicAvailable ? null : "Virtual USB endpoint requires dedicated VID/PID or explicit experimental opt-in.");
        }

        return new MicRouteDecision(
            pair.MicRoutingMode,
            modelSupportsStereoMic ? "Auto (A2DP stereo output + HFP on demand)" : "Windows Hands-Free (HFP)",
            AllowStereoMicStream: false,
            AllowHdVoiceLink: false,
            AllowWindowsHandsFree: !pair.DisableWindowsHandsFree,
            HandsFreeCurrentlyRecording: handsFreeRecordingNow,
            ActiveExternalMicId: null,
            WarningReason: null);
    }
}

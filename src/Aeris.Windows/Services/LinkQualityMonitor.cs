using System.Runtime.InteropServices;
using Aeris.Windows.Interop;

namespace Aeris.Windows.Services;

public sealed record LinkQualitySnapshot(
    string ActiveAudioPath,
    int SampleRateHz,
    int Channels,
    int BitsPerSample,
    string CodecStatus,
    bool IsCodecDirectlyConfirmed,
    string MicrophoneStatus,
    bool IsMonoHandsFreeWarning,
    string? WarningActionHint);

/// <summary>
/// Real-time audio link quality inspector (A15).
/// Reads exact WASAPI mix format (Hz / channels / bit depth) on the active AirPods endpoint.
/// Strictly honest about codecs: NEVER infers AAC/SBC from PCM; reports codec ONLY when directly confirmed
/// by the service's eSCO negotiation (e.g. CVSD / mSBC / LC3).
/// </summary>
public sealed class LinkQualityMonitor
{
    public LinkQualitySnapshot Inspect(
        string? activeRenderEndpointId,
        string? activeRenderEndpointName,
        MicPipelineSnapshot micSnap,
        bool isConnected)
    {
        if (!isConnected || string.IsNullOrWhiteSpace(activeRenderEndpointId))
        {
            return new LinkQualitySnapshot(
                "Disconnected",
                0, 0, 0,
                "Not connected",
                false,
                "Inactive",
                false,
                null);
        }

        int sampleRate = 0, channels = 0, bits = 0;
        ReadMixFormat(activeRenderEndpointId, out sampleRate, out channels, out bits);

        bool isHfpEndpoint = (activeRenderEndpointName ?? string.Empty).Contains("Hands-Free", StringComparison.OrdinalIgnoreCase);
        bool isMono = channels == 1 || isHfpEndpoint;

        string audioPath = micSnap.HdVoiceExperimentalActive && micSnap.ActiveVoiceCodecId.HasValue
            ? "HD Voice eSCO (Mono call link)"
            : isHfpEndpoint
                ? "Hands-Free (HFP Mono)"
                : channels >= 2 ? "A2DP Stereo" : "Bluetooth Audio";

        string codecStatus;
        bool codecConfirmed = false;
        if (micSnap.HdVoiceExperimentalActive && micSnap.ActiveVoiceCodecId is ushort cid)
        {
            codecConfirmed = true;
            codecStatus = cid switch
            {
                1 => "CVSD (8 kHz HFP)",
                2 => "mSBC (16 kHz WBS)",
                127 => "Apple LC3 (eSCO)",
                256 => "Apple Wideband (eSCO)",
                _ => $"HFP Codec #{cid}"
            };
        }
        else
        {
            // Windows A2DP user-mode Core Audio exposes only decoded PCM mix format, never the RF codec.
            codecStatus = isHfpEndpoint ? "HFP (managed by Windows)" : "Not exposed by Windows A2DP";
        }

        string micStatus = micSnap.State switch
        {
            MicPipelineState.Live => micSnap.HdVoiceExperimentalActive ? "HD Voice Active" : "Virtual Mic Active",
            MicPipelineState.BlockedByHandsFree => "Windows Hands-Free Active",
            _ => isHfpEndpoint ? "Hands-Free Mic" : "Standby"
        };

        string? warnHint = isMono
            ? "Audio is currently in Mono/Hands-Free mode. Close apps recording from the Hands-Free mic or switch to an external/virtual mic to restore A2DP Stereo."
            : null;

        return new LinkQualitySnapshot(
            audioPath,
            sampleRate,
            channels,
            bits,
            codecStatus,
            codecConfirmed,
            micStatus,
            isMono,
            warnHint);
    }

    private static void ReadMixFormat(string endpointId, out int sampleRate, out int channels, out int bits)
    {
        sampleRate = 0; channels = 0; bits = 0;
        CoreAudioInterop.IMMDeviceEnumerator? enumerator = null;
        CoreAudioInterop.IMMDevice? dev = null;
        CoreAudioInterop.IAudioClient? client = null;
        IntPtr fmtPtr = IntPtr.Zero;
        try
        {
            enumerator = (CoreAudioInterop.IMMDeviceEnumerator)new CoreAudioInterop.MMDeviceEnumeratorComObject();
            if (enumerator.GetDevice(endpointId, out dev) != 0 || dev is null) return;
            Guid iid = CoreAudioInterop.IID_IAudioClient;
            if (dev.Activate(ref iid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 ||
                obj is not CoreAudioInterop.IAudioClient ac) return;
            client = ac;
            if (client.GetMixFormat(out fmtPtr) != 0 || fmtPtr == IntPtr.Zero) return;
            var fmt = Marshal.PtrToStructure<CoreAudioInterop.WAVEFORMATEX>(fmtPtr);
            sampleRate = (int)fmt.nSamplesPerSec;
            channels = fmt.nChannels;
            bits = fmt.wBitsPerSample;
        }
        catch
        {
            // Ignored
        }
        finally
        {
            if (fmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fmtPtr);
            if (client is not null) try { Marshal.ReleaseComObject(client); } catch { }
            if (dev is not null) try { Marshal.ReleaseComObject(dev); } catch { }
            if (enumerator is not null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
    }
}

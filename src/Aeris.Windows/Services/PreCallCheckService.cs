using System.Runtime.InteropServices;
using Aeris.Core.Models;
using Aeris.Windows.Interop;

namespace Aeris.Windows.Services;

public sealed record PreCallCheckReport(
    string OutputEndpoint,
    string InputRoute,
    string ActiveDspChain,
    bool IsMicCurrentlyBusyInWindows,
    bool IsStereoOutputHealthy,
    string SummaryStatus);

/// <summary>
/// Pre-Call Check (A14): verifies input/output assignment, active DSP chain, mic contention,
/// and supports an explicit short in-memory voice audition (Raw vs DSP) that zeroes buffers immediately
/// and NEVER writes audio to disk or network.
/// </summary>
public sealed class PreCallCheckService
{
    public PreCallCheckReport Inspect(
        AudioEndpointService audioService,
        MicRouteDecision route,
        MicPipelineSnapshot micSnap,
        LinkQualitySnapshot link,
        bool isConnected)
    {
        bool micBusy = audioService.HasActiveVoiceCaptureSession();
        string output = isConnected ? (audioService.ActiveEndpointName ?? "AirPods Output") : "Disconnected";
        string dsp = $"{micSnap.ActiveDspMode} (48 kHz)";
        string summary = !isConnected
            ? "Connect AirPods before starting a call."
            : link.IsMonoHandsFreeWarning
                ? "Warning: Output is in Mono Hands-Free mode."
                : micBusy
                    ? "Ready — another app is currently using a microphone."
                    : "Ready for call (Stereo output + configured mic route).";

        return new PreCallCheckReport(
            output,
            route.EffectiveRouteLabel,
            dsp,
            micBusy,
            !link.IsMonoHandsFreeWarning && isConnected,
            summary);
    }

    /// <summary>
    /// Captures a short local voice sample strictly in RAM (~1.5s), optionally runs it through
    /// <see cref="MicPipelineService.ProcessInMemoryPreview"/> (for A/B DSP comparison), plays it back
    /// to the AirPods render endpoint, and immediately zeroes all RAM buffers in finally.
    /// </summary>
    public async Task<(bool Ok, string Message)> RunInMemoryVoiceCheckAsync(
        string? captureDeviceId,
        string? renderDeviceId,
        MicPipelineService micPipeline,
        bool applyDsp,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(renderDeviceId))
            return (false, "AirPods output device is not active.");

        short[]? captured = null;
        short[]? processed = null;
        try
        {
            captured = await Task.Run(() => CaptureShortMono48kInMemory(captureDeviceId, durationMs: 1500, ct), ct).ConfigureAwait(false);
            if (captured is null || captured.Length == 0)
                return (false, "Could not capture from microphone (check Windows microphone permissions).");

            short[] toPlay = applyDsp ? (processed = micPipeline.ProcessInMemoryPreview(captured)) : captured;
            bool played = await Task.Run(() => PlayMono48kInMemory(renderDeviceId, toPlay, ct), ct).ConfigureAwait(false);
            return played
                ? (true, applyDsp ? "Played processed DSP voice preview (buffer cleared)." : "Played raw voice preview (buffer cleared).")
                : (false, "Captured voice in RAM, but could not play back to AirPods output.");
        }
        finally
        {
            // Zero all transient audio RAM immediately — zero disk, zero persistence.
            if (captured is not null) Array.Clear(captured);
            if (processed is not null) Array.Clear(processed);
        }
    }

    private static short[]? CaptureShortMono48kInMemory(string? captureDeviceId, int durationMs, CancellationToken ct)
    {
        CoreAudioInterop.IMMDeviceEnumerator? enumerator = null;
        CoreAudioInterop.IMMDevice? dev = null;
        CoreAudioInterop.IAudioClient? client = null;
        CoreAudioInterop.IAudioCaptureClient? cap = null;
        IntPtr fmtPtr = IntPtr.Zero;
        try
        {
            enumerator = (CoreAudioInterop.IMMDeviceEnumerator)new CoreAudioInterop.MMDeviceEnumeratorComObject();
            int hr = !string.IsNullOrWhiteSpace(captureDeviceId)
                ? enumerator.GetDevice(captureDeviceId, out dev)
                : enumerator.GetDefaultAudioEndpoint(CoreAudioInterop.EDataFlow.eCapture, CoreAudioInterop.ERole.eCommunications, out dev);
            if (hr != 0 || dev is null) return null;

            Guid iid = CoreAudioInterop.IID_IAudioClient;
            if (dev.Activate(ref iid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 ||
                obj is not CoreAudioInterop.IAudioClient ac) return null;
            client = ac;

            if (client.GetMixFormat(out fmtPtr) != 0 || fmtPtr == IntPtr.Zero) return null;
            var fmt = Marshal.PtrToStructure<CoreAudioInterop.WAVEFORMATEX>(fmtPtr);
            int ch = Math.Max(1, (int)fmt.nChannels);
            int targetSamples = (int)Math.Clamp((long)fmt.nSamplesPerSec * durationMs / 1000, 4800, 144000);
            var samples = new List<short>(targetSamples);

            if (client.Initialize(CoreAudioInterop.AUDCLNT_SHAREMODE_SHARED, 0, 500_000, 0, fmtPtr, IntPtr.Zero) != 0)
                return null;
            Guid capIid = CoreAudioInterop.IID_IAudioCaptureClient;
            if (client.GetService(ref capIid, out var capObj) != 0 ||
                capObj is not CoreAudioInterop.IAudioCaptureClient cc) return null;
            cap = cc;
            if (client.Start() != 0) return null;

            long deadline = Environment.TickCount64 + durationMs + 500;
            while (!ct.IsCancellationRequested && samples.Count < targetSamples && Environment.TickCount64 < deadline)
            {
                while (cap.GetNextPacketSize(out uint pkt) == 0 && pkt > 0)
                {
                    if (cap.GetBuffer(out IntPtr ptr, out uint frames, out uint flags, out _, out _) != 0) break;
                    try
                    {
                        bool silent = (flags & CoreAudioInterop.AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                        unsafe
                        {
                            float* src = (float*)ptr;
                            for (uint i = 0; i < frames && samples.Count < targetSamples; i++)
                            {
                                float val = 0f;
                                if (!silent && ptr != IntPtr.Zero)
                                {
                                    for (int c = 0; c < ch; c++) val += src[i * ch + c];
                                    val /= ch;
                                }
                                samples.Add((short)Math.Clamp(val * 32767f, short.MinValue, short.MaxValue));
                            }
                        }
                    }
                    finally { cap.ReleaseBuffer(frames); }
                }
                Thread.Sleep(15);
            }
            return samples.ToArray();
        }
        catch
        {
            return null;
        }
        finally
        {
            if (client is not null) try { client.Stop(); } catch { }
            if (fmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fmtPtr);
            if (cap is not null) try { Marshal.ReleaseComObject(cap); } catch { }
            if (client is not null) try { Marshal.ReleaseComObject(client); } catch { }
            if (dev is not null) try { Marshal.ReleaseComObject(dev); } catch { }
            if (enumerator is not null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
    }

    private static bool PlayMono48kInMemory(string renderDeviceId, short[] pcm, CancellationToken ct)
    {
        CoreAudioInterop.IMMDeviceEnumerator? enumerator = null;
        CoreAudioInterop.IMMDevice? dev = null;
        CoreAudioInterop.IAudioClient? client = null;
        CoreAudioInterop.IAudioRenderClient? render = null;
        IntPtr fmtPtr = IntPtr.Zero;
        try
        {
            enumerator = (CoreAudioInterop.IMMDeviceEnumerator)new CoreAudioInterop.MMDeviceEnumeratorComObject();
            if (enumerator.GetDevice(renderDeviceId, out dev) != 0 || dev is null) return false;
            Guid iid = CoreAudioInterop.IID_IAudioClient;
            if (dev.Activate(ref iid, CoreAudioInterop.CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 ||
                obj is not CoreAudioInterop.IAudioClient ac) return false;
            client = ac;

            if (client.GetMixFormat(out fmtPtr) != 0 || fmtPtr == IntPtr.Zero) return false;
            var fmt = Marshal.PtrToStructure<CoreAudioInterop.WAVEFORMATEX>(fmtPtr);
            int ch = Math.Max(1, (int)fmt.nChannels);
            if (client.Initialize(CoreAudioInterop.AUDCLNT_SHAREMODE_SHARED, 0, 500_000, 0, fmtPtr, IntPtr.Zero) != 0)
                return false;
            if (client.GetBufferSize(out uint bufFrames) != 0 || bufFrames == 0) return false;

            Guid rIid = CoreAudioInterop.IID_IAudioRenderClient;
            if (client.GetService(ref rIid, out var rObj) != 0 ||
                rObj is not CoreAudioInterop.IAudioRenderClient rc) return false;
            render = rc;
            if (client.Start() != 0) return false;

            int pos = 0;
            while (!ct.IsCancellationRequested && pos < pcm.Length)
            {
                if (client.GetCurrentPadding(out uint pad) != 0) break;
                uint avail = bufFrames > pad ? bufFrames - pad : 0;
                int write = (int)Math.Min(avail, (uint)(pcm.Length - pos));
                if (write > 0 && render.GetBuffer((uint)write, out IntPtr dstPtr) == 0 && dstPtr != IntPtr.Zero)
                {
                    unsafe
                    {
                        float* dst = (float*)dstPtr;
                        for (int i = 0; i < write; i++)
                        {
                            float s = pcm[pos + i] / 32768f;
                            for (int c = 0; c < ch; c++) dst[i * ch + c] = s;
                        }
                    }
                    render.ReleaseBuffer((uint)write, 0);
                    pos += write;
                }
                Thread.Sleep(15);
            }
            Thread.Sleep(120);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (client is not null) try { client.Stop(); } catch { }
            if (fmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fmtPtr);
            if (render is not null) try { Marshal.ReleaseComObject(render); } catch { }
            if (client is not null) try { Marshal.ReleaseComObject(client); } catch { }
            if (dev is not null) try { Marshal.ReleaseComObject(dev); } catch { }
            if (enumerator is not null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
    }
}

using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Aeris.Audio;
using Aeris.Core.Models;

namespace Aeris.Windows.Services;

public enum MicPipelineState
{
    Inactive = 0,
    Starting = 1,
    Live = 2,
    UnavailableNotOptedIn = 3,
    BlockedByHandsFree = 4,
    UnsupportedModel = 5,
    Problem = 6
}

public sealed record MicPipelineSnapshot(
    MicPipelineState State,
    string StatusText,
    AerisMicMode ActiveDspMode,
    bool VirtualUsbMicAttached,
    bool AppCapturingVirtualMic,
    bool StereoMicStreaming,
    bool HdVoiceExperimentalActive,
    ushort? ActiveVoiceCodecId,
    DspTimingMetrics DspMetrics,
    JitterBufferStats JitterStats,
    string? FaultDetail);

/// <summary>
/// Real-time AirPods microphone pipeline (W11, W13, W14, W16).
/// - Connects to \\.\pipe\Aeris.Mic to coordinate the virtual USB mic (when legally configured / opted-in)
/// - Processes audio frames through lock-free zero-allocation VoiceDspChain (Raw / Standard / Voice Isolation / Wide Spectrum)
/// - Handles AAP 0x58 stereo mic framing, 0x0E audio state reports, and experimental HD Voice 0x04/0x05 events
/// - Never writes audio to disk, never starts 0x58 while Windows Hands-Free is recording.
/// </summary>
public sealed class MicPipelineService : IDisposable
{
    private readonly AerisAapClient _aap;
    private readonly VoiceDspChain _dsp = new(AerisMicMode.Standard, new VoiceEnhancementSettings());
    private readonly AdaptiveJitterBuffer _localJitter = new();
    private readonly object _gate = new();

    private NamedPipeClientStream? _micPipe;
    private CancellationTokenSource? _pipeCts;
    private MicPipelineState _state = MicPipelineState.Inactive;
    private string _statusText = "Mic pipeline idle";
    private string? _faultDetail;
    private bool _virtualUsbAvailable;
    private bool _appCapturing;
    private bool _stereoMicReportedOn;
    private bool _hdVoiceActive;
    private ushort? _voiceCodecId;
    private ulong _connectedAddress;
    private string _connectedName = string.Empty;
    private bool _modelSupportsStereoMic;
    private bool _experimentalUsbOptIn;
    private bool _keepMicWarm;
    private long _sampleClock;
    private bool _disposed;

    // Pre-allocated audio scratch buffers (zero allocations on audio path)
    private readonly float[] _dspFloatBuf = new float[VoiceDspChain.FrameSamples];
    private readonly short[] _dspShortBuf = new short[VoiceDspChain.FrameSamples];
    private readonly byte[] _pipeTxBuf = new byte[9 + VoiceDspChain.FrameSamples * 2];

    public VoiceDspChain Dsp => _dsp;
    public event EventHandler<MicPipelineSnapshot>? SnapshotChanged;

    public MicPipelineService(AerisAapClient aap)
    {
        _aap = aap;
        _aap.RawPacketReceived += OnRawAapPacket;
        _aap.VoiceLinkStateChanged += OnVoiceLinkStateChanged;
        _aap.VoiceDataReceived += OnVoiceDataReceived;
    }

    public MicPipelineSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return new MicPipelineSnapshot(
                _state,
                _statusText,
                _dsp.Mode,
                _virtualUsbAvailable,
                _appCapturing,
                _stereoMicReportedOn,
                _hdVoiceActive,
                _voiceCodecId,
                _dsp.GetMetrics(),
                _localJitter.GetStats(),
                _faultDetail);
        }
    }

    public static bool ModelSupportsStereoMic(AirPodsModel model) => model is
        AirPodsModel.AirPodsPro2 or
        AirPodsModel.AirPodsPro2UsbC or
        AirPodsModel.AirPodsPro3 or
        AirPodsModel.AirPods4 or
        AirPodsModel.AirPods4Anc or
        AirPodsModel.AirPods5 or
        AirPodsModel.AirPodsMax2;

    /// <summary>
    /// Hot-swaps Voice DSP mode and enhancement toggles lock-free on the next frame boundary (W14).
    /// Does not interrupt Bluetooth or active capture.
    /// </summary>
    public void ApplyDspSettings(PairProfileSettings pair)
    {
        var mode = pair.MicDspMode switch
        {
            MicDspModePreference.Raw => AerisMicMode.Raw,
            MicDspModePreference.VoiceIsolation => AerisMicMode.VoiceIsolation,
            MicDspModePreference.WideSpectrum => AerisMicMode.WideSpectrum,
            _ => AerisMicMode.Standard
        };

        var enhance = new VoiceEnhancementSettings
        {
            HighPassFilter = pair.MicHighPassFilter,
            BackgroundSuppression = pair.MicBackgroundSuppression,
            AutoLevelAgc = pair.MicAutoLevelAgc,
            PeakLimiter = pair.MicPeakLimiter,
            FullRangePresence = pair.MicFullRangePresence,
            SuppressionStrength = Math.Clamp(pair.MicSuppressionStrength, 0f, 1f)
        };

        _dsp.SwapConfiguration(mode, enhance);
        RaiseSnapshot();
    }

    public void UpdateConnection(
        ulong bluetoothAddress,
        string deviceName,
        AirPodsModel model,
        PairProfileSettings pair,
        MicRouteDecision routeDecision,
        bool isConnected)
    {
        ApplyDspSettings(pair);

        lock (_gate)
        {
            if (_disposed) return;

            if (!isConnected || bluetoothAddress == 0)
            {
                _connectedAddress = 0;
                _connectedName = string.Empty;
                _modelSupportsStereoMic = false;
                _stereoMicReportedOn = false;
                _hdVoiceActive = false;
                _voiceCodecId = null;
                _keepMicWarm = false;
                _state = MicPipelineState.Inactive;
                _statusText = "Disconnected";
                _faultDetail = null;
                SendMicDeviceAnnouncementLocked(0, string.Empty, false, false, false);
                RaiseSnapshotLocked();
                return;
            }

            _connectedAddress = bluetoothAddress;
            _connectedName = deviceName;
            _modelSupportsStereoMic = ModelSupportsStereoMic(model);
            _experimentalUsbOptIn = pair.VirtualMicExperimentalOptIn;
            _keepMicWarm = pair.LowMicLatencyEnabled;

            // Synchronize experimental HD Voice opt-in flag with AerisService (off by default!)
            bool hdWanted = routeDecision.AllowHdVoiceLink && pair.HdVoiceExperimentalEnabled && pair.DisableWindowsHandsFree;
            if (hdWanted != _hdVoiceActive)
            {
                _hdVoiceActive = hdWanted;
                _ = Task.Run(() => AerisServicePipes.SendSetHdVoice(bluetoothAddress, hdWanted));
            }

            if (routeDecision.HandsFreeCurrentlyRecording)
            {
                _state = MicPipelineState.BlockedByHandsFree;
                _statusText = "Hands-Free active (0x58 paused)";
                _faultDetail = routeDecision.WarningReason;
            }
            else if (!_modelSupportsStereoMic && !hdWanted)
            {
                _state = MicPipelineState.UnsupportedModel;
                _statusText = "Model uses native Hands-Free";
                _faultDetail = null;
            }
            else if (!_experimentalUsbOptIn && !hdWanted)
            {
                _state = MicPipelineState.UnavailableNotOptedIn;
                _statusText = routeDecision.EffectiveRouteLabel;
                _faultDetail = routeDecision.WarningReason;
            }
            else
            {
                EnsureMicPipeConnectedLocked();
                SendMicDeviceAnnouncementLocked(bluetoothAddress, deviceName, reported: true, hdVoice: hdWanted && !_modelSupportsStereoMic, optIn: _experimentalUsbOptIn);
                _state = _appCapturing || _stereoMicReportedOn ? MicPipelineState.Live : MicPipelineState.Inactive;
                _statusText = _appCapturing ? "Virtual mic capturing" : routeDecision.EffectiveRouteLabel;
                _faultDetail = routeDecision.WarningReason;
            }

            RaiseSnapshotLocked();
        }
    }

    /// <summary>
    /// Runs an in-memory, zero-disk-write real-time DSP pass over a PCM buffer (used by Pre-Call Check A14 &amp; diagnostics).
    /// </summary>
    public short[] ProcessInMemoryPreview(ReadOnlySpan<short> inputPcm48k)
    {
        short[] output = new short[inputPcm48k.Length];
        float[] frame = new float[VoiceDspChain.FrameSamples];
        int pos = 0;
        while (pos < inputPcm48k.Length)
        {
            int count = Math.Min(VoiceDspChain.FrameSamples, inputPcm48k.Length - pos);
            Span<float> slice = frame.AsSpan(0, count);
            VoiceDspChain.Int16ToFloat(inputPcm48k.Slice(pos, count), slice);
            _dsp.ProcessFrame(slice);
            VoiceDspChain.FloatToInt16(slice, output.AsSpan(pos, count));
            pos += count;
        }
        return output;
    }

    private void OnRawAapPacket(ReadOnlyMemory<byte> memory)
    {
        ReadOnlySpan<byte> packet = memory.Span;
        if (AapMicProtocol.TryParseAudioState(packet, out var report))
        {
            bool changed = false;
            lock (_gate)
            {
                if (_stereoMicReportedOn != report.MicStreamingBit)
                {
                    _stereoMicReportedOn = report.MicStreamingBit;
                    if (_stereoMicReportedOn && _state == MicPipelineState.Starting)
                    {
                        _state = MicPipelineState.Live;
                        _statusText = "AirPods 0x58 mic live";
                    }
                    changed = true;
                }
            }
            if (changed) RaiseSnapshot();
            return;
        }

        if (AapMicProtocol.IsMicAudioFrame(packet))
        {
            // Zero-copy AU header parse to track AirPods clock continuity (AAC-ELD decode hooks in when native decoder present)
            Span<AapMicAccessUnit> units = stackalloc AapMicAccessUnit[8];
            int n = AapMicProtocol.ParseAccessUnits(packet, units);
            if (n > 0)
            {
                lock (_gate)
                {
                    if (_state == MicPipelineState.Starting)
                    {
                        _state = MicPipelineState.Live;
                        _statusText = "AirPods 0x58 frames receiving";
                        RaiseSnapshotLocked();
                    }
                }
            }
        }
    }

    private void OnVoiceLinkStateChanged(object? sender, VoiceLinkStateEvent e)
    {
        lock (_gate)
        {
            _voiceCodecId = e.State == 1 ? e.CodecId : null;
            if (e.State == 2 && _hdVoiceActive)
            {
                _state = MicPipelineState.Problem;
                _statusText = "HD Voice link failed";
                _faultDetail = "No supported eSCO codec answered by Bluetooth adapter.";
            }
            else if (e.State == 1 && _hdVoiceActive)
            {
                _state = MicPipelineState.Live;
                _statusText = $"HD Voice active (codec {e.CodecId})";
                _faultDetail = null;
            }
            RaiseSnapshotLocked();
        }
    }

    private void OnVoiceDataReceived(ReadOnlyMemory<byte> payload)
    {
        // CVSD (codec 1) raw 8kHz s16le fallback path: upsample -> VoiceDspChain -> Aeris.Mic pipe
        bool isCvsd;
        lock (_gate) isCvsd = _hdVoiceActive && _voiceCodecId == 1 && _appCapturing;
        if (!isCvsd || payload.Length < 2) return;

        ReadOnlySpan<short> pcm8k = MemoryMarshal.Cast<byte, short>(payload.Span[..(payload.Length & ~1)]);
        int max48 = pcm8k.Length * 6;
        Span<short> pcm48 = max48 <= 512 ? stackalloc short[max48] : new short[max48];
        int produced = AapMicProtocol.Upsample8kTo48k(pcm8k, pcm48);
        PushPcm48kThroughDsp(pcm48[..produced]);
    }

    private void PushPcm48kThroughDsp(ReadOnlySpan<short> pcm48)
    {
        int offset = 0;
        while (offset < pcm48.Length)
        {
            int count = Math.Min(VoiceDspChain.FrameSamples, pcm48.Length - offset);
            Span<float> fSlice = _dspFloatBuf.AsSpan(0, count);
            Span<short> sSlice = _dspShortBuf.AsSpan(0, count);
            VoiceDspChain.Int16ToFloat(pcm48.Slice(offset, count), fSlice);
            _dsp.ProcessFrame(fSlice);
            VoiceDspChain.FloatToInt16(fSlice, sSlice);

            long pos = _sampleClock;
            _sampleClock += count;
            _localJitter.Push(sSlice, pos);
            TryWritePcmToMicPipe(pos, sSlice);
            offset += count;
        }
    }

    private void EnsureMicPipeConnectedLocked()
    {
        if (_micPipe is { IsConnected: true }) return;
        _pipeCts?.Cancel();
        _pipeCts?.Dispose();
        _pipeCts = new CancellationTokenSource();
        var ct = _pipeCts.Token;

        _ = Task.Run(async () =>
        {
            var pipe = AerisServicePipes.Connect(AerisServicePipes.MicPipe, out _);
            if (pipe is null) return;

            lock (_gate)
            {
                if (_disposed) { pipe.Dispose(); return; }
                _micPipe = pipe;
                if (_connectedAddress != 0)
                {
                    SendMicDeviceAnnouncementLocked(_connectedAddress, _connectedName, true, _hdVoiceActive && !_modelSupportsStereoMic, _experimentalUsbOptIn);
                }
            }

            byte[] buf = new byte[16];
            try
            {
                while (!ct.IsCancellationRequested && pipe.IsConnected)
                {
                    int n = await AerisServicePipes.ReadMessageAsync(pipe, buf, ct).ConfigureAwait(false);
                    if (n <= 0) break;
                    if (buf[0] == AerisServicePipes.MicCaptureMessage && n >= 2)
                    {
                        HandleServiceCaptureState(buf[1]);
                    }
                }
            }
            catch
            {
                // Pipe closed
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_micPipe, pipe))
                    {
                        _micPipe = null;
                        _appCapturing = false;
                        _virtualUsbAvailable = false;
                    }
                }
                pipe.Dispose();
                RaiseSnapshot();
            }
        }, ct);
    }

    private void HandleServiceCaptureState(byte captureByte)
    {
        bool startStream = false;
        bool stopStream = false;
        bool hdVoice;
        lock (_gate)
        {
            _virtualUsbAvailable = captureByte != 2;
            bool nowCapturing = captureByte == 1;
            hdVoice = _hdVoiceActive;
            if (nowCapturing != _appCapturing)
            {
                _appCapturing = nowCapturing;
                if (nowCapturing)
                {
                    _state = MicPipelineState.Starting;
                    _statusText = "Starting AirPods mic stream...";
                    startStream = true;
                }
                else
                {
                    _state = MicPipelineState.Inactive;
                    _statusText = "Mic standby";
                    stopStream = !_keepMicWarm;
                }
            }
            else if (captureByte == 2)
            {
                _state = MicPipelineState.UnavailableNotOptedIn;
                _statusText = "Virtual USB mic not attached";
            }
            RaiseSnapshotLocked();
        }

        if (startStream)
        {
            _ = hdVoice ? _aap.SendVoiceControlAsync(true) : _aap.SendStartStereoMicAsync();
        }
        else if (stopStream)
        {
            _ = hdVoice ? _aap.SendVoiceControlAsync(false) : _aap.SendStopStereoMicAsync();
        }
    }

    private void SendMicDeviceAnnouncementLocked(ulong address, string name, bool reported, bool hdVoice, bool optIn)
    {
        var pipe = _micPipe;
        if (pipe is null || !pipe.IsConnected) return;
        try
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(name ?? string.Empty);
            byte[] msg = new byte[10 + nameBytes.Length];
            msg[0] = AerisServicePipes.MicDeviceMessage;
            BinaryPrimitives.WriteUInt64LittleEndian(msg.AsSpan(1, 8), address);
            byte flags = 0;
            if (reported) flags |= AerisServicePipes.MicFlagNameReported;
            if (hdVoice) flags |= AerisServicePipes.MicFlagHdVoice;
            if (optIn) flags |= AerisServicePipes.MicFlagExperimentalUsbOptIn;
            msg[9] = flags;
            nameBytes.CopyTo(msg, 10);
            pipe.Write(msg);
        }
        catch
        {
            // Ignored
        }
    }

    private void TryWritePcmToMicPipe(long position, ReadOnlySpan<short> samples)
    {
        NamedPipeClientStream? pipe;
        lock (_gate) pipe = _micPipe;
        if (pipe is null || !pipe.IsConnected) return;
        try
        {
            int bytes = samples.Length * 2;
            _pipeTxBuf[0] = AerisServicePipes.MicPcmMessage;
            BinaryPrimitives.WriteInt64LittleEndian(_pipeTxBuf.AsSpan(1, 8), position);
            MemoryMarshal.AsBytes(samples).CopyTo(_pipeTxBuf.AsSpan(9, bytes));
            pipe.Write(_pipeTxBuf, 0, 9 + bytes);
        }
        catch
        {
            // Ignored
        }
    }

    private void RaiseSnapshot()
    {
        SnapshotChanged?.Invoke(this, GetSnapshot());
    }

    private void RaiseSnapshotLocked()
    {
        var snap = new MicPipelineSnapshot(
            _state,
            _statusText,
            _dsp.Mode,
            _virtualUsbAvailable,
            _appCapturing,
            _stereoMicReportedOn,
            _hdVoiceActive,
            _voiceCodecId,
            _dsp.GetMetrics(),
            _localJitter.GetStats(),
            _faultDetail);
        ThreadPool.QueueUserWorkItem(_ => SnapshotChanged?.Invoke(this, snap));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _aap.RawPacketReceived -= OnRawAapPacket;
        _aap.VoiceLinkStateChanged -= OnVoiceLinkStateChanged;
        _aap.VoiceDataReceived -= OnVoiceDataReceived;
        _pipeCts?.Cancel();
        _pipeCts?.Dispose();
        _micPipe?.Dispose();
    }
}

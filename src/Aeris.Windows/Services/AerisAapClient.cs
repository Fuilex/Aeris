// Aeris 2.0 — Direct Apple Accessory Protocol (AAP, L2CAP PSM 0x1001) client over \\.\pipe\Aeris.Aap.
// Handshake and session lifecycle aligned with WPods v0.4.5 (GPL-3.0).

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Pipes;
using Aeris.Core.Models;
using Aeris.Core.Protocol;
using Aeris.Core.Services;

namespace Aeris.Windows.Services;

public readonly record struct VoiceLinkStateEvent(byte State, ushort CodecId, byte IntervalSlots, ushort RxLength, ushort TxLength);

/// <summary>
/// Manages the live AAP L2CAP session to the connected AirPods through AerisService's named pipe.
/// Implements IListeningModeTransport and provides real bidirectional control + event notifications.
/// </summary>
public sealed class AerisAapClient : IListeningModeTransport, IDisposable
{
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly object _sessionGate = new();

    private NamedPipeClientStream? _pipe;
    private CancellationTokenSource? _sessionCts;
    private Task? _readTask;
    private TaskCompletionSource<bool>? _firstPacketTcs;
    private ulong _connectedAddress;
    private bool _disposed;

    public bool IsConnected => Status == DriverIntegrationStatus.Connected && _pipe is { IsConnected: true };
    public DriverIntegrationStatus Status { get; private set; } = DriverIntegrationStatus.NotInstalled;
    public string LastError { get; private set; } = string.Empty;
    public bool CallAudioActive { get; private set; }

    public event EventHandler<AacpParsedEvent>? PacketParsed;
    public event Action<ReadOnlyMemory<byte>>? RawPacketReceived;
    public event EventHandler<DriverIntegrationStatus>? StatusChanged;
    public event EventHandler<bool>? CallAudioChanged;
    public event EventHandler<VoiceLinkStateEvent>? VoiceLinkStateChanged;
    public event Action<ReadOnlyMemory<byte>>? VoiceDataReceived;

    public void UpdateServiceAvailability(AerisServiceStatus serviceStatus)
    {
        if (_disposed) return;

        if (serviceStatus == AerisServiceStatus.Running)
        {
            if (Status != DriverIntegrationStatus.Connected)
            {
                SetStatus(DriverIntegrationStatus.AvailableDisconnected);
            }
        }
        else if (serviceStatus is AerisServiceStatus.NotInstalled)
        {
            DisconnectInternal();
            SetStatus(DriverIntegrationStatus.NotInstalled);
        }
        else
        {
            DisconnectInternal();
            SetStatus(serviceStatus is AerisServiceStatus.NativeGuard or AerisServiceStatus.Unsupported
                ? DriverIntegrationStatus.Error
                : DriverIntegrationStatus.AvailableDisconnected);
        }
    }

    public async Task<bool> ConnectAsync(string bluetoothAddressHex, CancellationToken ct = default)
    {
        if (_disposed || !TryParseBluetoothAddress(bluetoothAddressHex, out ulong address))
        {
            return false;
        }

        lock (_sessionGate)
        {
            if (_pipe is { IsConnected: true } && _connectedAddress == address)
            {
                return true;
            }
        }

        DisconnectInternal();

        NamedPipeClientStream? pipe = await Task.Run(() => AerisServicePipes.OpenAap(address, out int openErr) is { } p
            ? (Pipe: (NamedPipeClientStream?)p, Error: 0)
            : (Pipe: (NamedPipeClientStream?)null, Error: openErr), ct).ConfigureAwait(false) is var res && res.Pipe is not null
            ? res.Pipe
            : null;

        if (pipe is null)
        {
            LastError = DescribeOpenError(res.Error);
            AerisClientLog.Info("aap", $"OpenAap({bluetoothAddressHex}) failed err={res.Error} ({LastError})");
            if (res.Error == AerisServicePipes.ErrorFileNotFound)
                SetStatus(DriverIntegrationStatus.NotInstalled);
            else if (Status == DriverIntegrationStatus.Connected)
                SetStatus(DriverIntegrationStatus.AvailableDisconnected);
            return false;
        }

        var sessionCts = new CancellationTokenSource();
        var firstPacketTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_sessionGate)
        {
            if (_disposed)
            {
                pipe.Dispose();
                sessionCts.Dispose();
                return false;
            }
            _pipe = pipe;
            _sessionCts = sessionCts;
            _connectedAddress = address;
            _firstPacketTcs = firstPacketTcs;
            _readTask = Task.Run(() => ReadLoopAsync(pipe, sessionCts.Token));
        }

        // Exact WPods v0.4.5 handshake sequence (read-only on connect: never auto-writes user settings on open):
        // 1. Send Handshake
        // 2. Await first inbound AAP packet (up to 10 s)
        // 3. Wait 100 ms
        // 4. Send FeatureFlags (0x4D) + RequestNotifications (0x0F)
        // 5. Enable Custom EQ read/write capability (0x29)
        if (!await SendRawAsync(AacpPacketBuilder.BuildHandshake(), ct).ConfigureAwait(false))
        {
            LastError = "Handshake write failed";
            DisconnectInternal();
            return false;
        }

        try
        {
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct, sessionCts.Token);
            waitCts.CancelAfter(HandshakeTimeout);
            bool gotReply = await firstPacketTcs.Task.WaitAsync(waitCts.Token).ConfigureAwait(false);
            if (!gotReply)
            {
                LastError = "AAP channel closed during handshake";
                DisconnectInternal();
                return false;
            }

            await Task.Delay(100, waitCts.Token).ConfigureAwait(false);

            if (!await SendRawAsync(AacpPacketBuilder.BuildFeatureFlags(), waitCts.Token).ConfigureAwait(false) ||
                !await SendRawAsync(AacpPacketBuilder.BuildRequestNotifications(earDetectionEnabled: true), waitCts.Token).ConfigureAwait(false))
            {
                LastError = "Failed to send feature flags";
                DisconnectInternal();
                return false;
            }

            await Task.Delay(40, waitCts.Token).ConfigureAwait(false);
            await SendRawAsync(AacpPacketBuilder.BuildEqFeatureEnable(), waitCts.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            LastError = "Handshake interrupted or timed out";
            DisconnectInternal();
            return false;
        }

        lock (_sessionGate)
        {
            if (_disposed || !ReferenceEquals(_pipe, pipe) || !pipe.IsConnected)
                return false;
        }

        LastError = string.Empty;
        AerisClientLog.Info("aap", $"Connected & handshake complete ({bluetoothAddressHex})");
        SetStatus(DriverIntegrationStatus.Connected);
        return true;
    }

    public void Disconnect()
    {
        DisconnectInternal();
        if (Status == DriverIntegrationStatus.Connected)
        {
            SetStatus(DriverIntegrationStatus.AvailableDisconnected);
        }
    }

    public Task<bool> SendListeningModeAsync(ListeningMode mode, CancellationToken cancellationToken) =>
        SendRawAsync(AacpPacketBuilder.BuildSetListeningMode(mode), cancellationToken);

    public Task<bool> SendConversationAwarenessAsync(bool enabled, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetConversationAwareness(enabled), ct);

    public Task<bool> SendPersonalizedVolumeAsync(bool enabled, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetPersonalizedVolume(enabled), ct);

    public Task<bool> SendAllowOffOptionAsync(bool allowed, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetAllowOffOption(allowed), ct);

    public Task<bool> SendMicrophoneModeAsync(MicrophoneMode mode, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetMicrophoneMode(mode), ct);

    public Task<bool> SendPressSpeedAsync(PressSpeed speed, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetPressSpeed(speed), ct);

    public Task<bool> SendHoldDurationAsync(HoldDuration duration, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetHoldDuration(duration), ct);

    public Task<bool> SendStemModesAsync(StemModes modes, CancellationToken ct = default) =>
        AacpPacketBuilder.IsValidStemModes(modes)
            ? SendRawAsync(AacpPacketBuilder.BuildSetStemModes(modes), ct)
            : Task.FromResult(false);

    public Task<bool> SendEarDetectionAsync(bool enabled, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetEarDetection(enabled), ct);

    public Task<bool> SendOneBudAncAsync(bool enabled, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetOneBudAnc(enabled), ct);

    public Task<bool> SendAdaptiveNoiseStrengthAsync(int level0To100, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetAdaptiveNoiseStrength(level0To100), ct);

    public Task<bool> SendChimeVolumeAsync(int level0To100, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetChimeVolume(level0To100), ct);

    public Task<bool> SendRenameDeviceAsync(string newName, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildRenameDevice(newName), ct);

    public Task<bool> SendCustomEqAsync(CustomEqSettings settings, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetCustomEq(settings), ct);

    public Task<bool> SendStartStereoMicAsync(CancellationToken ct = default) =>
        SendRawAsync(Aeris.Audio.AapMicProtocol.BuildStartMicrophone(), ct);

    public Task<bool> SendStopStereoMicAsync(CancellationToken ct = default) =>
        SendRawAsync(Aeris.Audio.AapMicProtocol.BuildStopMicrophone(), ct);

    public Task<bool> SendVoiceControlAsync(bool start, CancellationToken ct = default) =>
        SendRawAsync([AerisServicePipes.VoiceControlMessage, start ? (byte)1 : (byte)0], ct);

    public Task<bool> SendHearingAidAsync(bool enabled, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetHearingAid(enabled), ct);

    public Task<bool> SendHearingAssistAsync(bool enabled, CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildSetHearingAssist(enabled), ct);

    public Task<bool> SendMediaAssistAsync(ReadOnlySpan<byte> reported140ByteRecord, bool callsEnabled, bool mediaEnabled, CancellationToken ct = default)
    {
        if (!AacpPacketBuilder.IsValidMediaAssistRecord(reported140ByteRecord) || reported140ByteRecord[9] != 0x01)
            return Task.FromResult(false);
        return SendRawAsync(AacpPacketBuilder.BuildSetMediaAssist(reported140ByteRecord, callsEnabled, mediaEnabled), ct);
    }

    public async Task<bool> StartHeartRateSessionAsync(byte sequence = 1, CancellationToken ct = default)
    {
        await SendRawAsync(AacpPacketBuilder.BuildHeartRateConnectService0(), ct).ConfigureAwait(false);
        await SendRawAsync(AacpPacketBuilder.BuildHeartRateCapabilitiesService0(), ct).ConfigureAwait(false);
        await SendRawAsync(AacpPacketBuilder.BuildHeartRateConnectService4(), ct).ConfigureAwait(false);
        await SendRawAsync(AacpPacketBuilder.BuildHeartRateCapabilitiesService4(), ct).ConfigureAwait(false);
        bool ok = await SendRawAsync(AacpPacketBuilder.BuildHeartRatePower(true), ct).ConfigureAwait(false);
        if (!ok) return false;
        await Task.Delay(50, ct).ConfigureAwait(false);
        return await SendRawAsync(AacpPacketBuilder.BuildHeartRateStream(sequence, AacpPacketBuilder.HeartRateService, 1_000_000), ct).ConfigureAwait(false);
    }

    public Task<bool> StopHeartRateSessionAsync(CancellationToken ct = default) =>
        SendRawAsync(AacpPacketBuilder.BuildHeartRatePower(false), ct);

    public async Task<bool> SendRawAsync(byte[] packet, CancellationToken ct = default)
    {
        NamedPipeClientStream? pipe;
        CancellationToken sessionToken;
        lock (_sessionGate)
        {
            pipe = _pipe;
            sessionToken = _sessionCts?.Token ?? CancellationToken.None;
        }

        if (pipe is null || !pipe.IsConnected || sessionToken.IsCancellationRequested)
            return false;

        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!pipe.IsConnected || sessionToken.IsCancellationRequested)
                return false;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct, sessionToken);
            timeoutCts.CancelAfter(WriteTimeout);
            await pipe.WriteAsync(packet, timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            LastError = $"Write failed: {ex.Message}";
            return false;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ReadLoopAsync(NamedPipeClientStream pipe, CancellationToken ct)
    {
        byte[] buffer = new byte[1 + 65536];
        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                int n = await AerisServicePipes.ReadMessageAsync(pipe, buffer, ct).ConfigureAwait(false);
                if (n == 0) break;

                byte kind = buffer[0];
                switch (kind)
                {
                    case AerisServicePipes.AapPacket when n > 1:
                        _firstPacketTcs?.TrySetResult(true);
                        if (RawPacketReceived is { } rawHandler)
                        {
                            byte[] copy = new byte[n - 1];
                            Buffer.BlockCopy(buffer, 1, copy, 0, n - 1);
                            rawHandler.Invoke(copy);
                        }
                        if (AacpPacketParser.TryParse(buffer.AsSpan(1, n - 1), out var parsed) && parsed is not null)
                        {
                            PacketParsed?.Invoke(this, parsed);
                        }
                        break;

                    case AerisServicePipes.AapEnded:
                        int err = n >= 5 ? BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(1)) : 0;
                        LastError = err == AerisServicePipes.ErrorNotConnected
                            ? "Bluetooth ACL link lost"
                            : err == 0 ? "Channel closed by AirPods" : $"Channel ended ({err})";
                        return;

                    case AerisServicePipes.AapCallAudio when n >= 2:
                        bool active = buffer[1] != 0;
                        if (CallAudioActive != active)
                        {
                            CallAudioActive = active;
                            CallAudioChanged?.Invoke(this, active);
                        }
                        break;

                    case AerisServicePipes.VoiceStateMessage when n >= 9:
                        byte st = buffer[1];
                        ushort codec = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(2, 2));
                        byte slots = buffer[4];
                        ushort rxLen = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(5, 2));
                        ushort txLen = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(7, 2));
                        VoiceLinkStateChanged?.Invoke(this, new VoiceLinkStateEvent(st, codec, slots, rxLen, txLen));
                        break;

                    case AerisServicePipes.VoiceDataMessage when n > 1:
                        if (VoiceDataReceived is { } vHandler)
                        {
                            byte[] vcopy = new byte[n - 1];
                            Buffer.BlockCopy(buffer, 1, vcopy, 0, n - 1);
                            vHandler.Invoke(vcopy);
                        }
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal close.
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidDataException)
        {
            LastError = ex.Message;
        }
        finally
        {
            _firstPacketTcs?.TrySetResult(false);
            bool wasCurrent;
            lock (_sessionGate)
            {
                wasCurrent = ReferenceEquals(_pipe, pipe);
                if (wasCurrent)
                {
                    _pipe = null;
                    _connectedAddress = 0;
                }
            }
            if (wasCurrent)
            {
                try { pipe.Dispose(); } catch { }
                if (Status == DriverIntegrationStatus.Connected)
                    SetStatus(DriverIntegrationStatus.AvailableDisconnected);
            }
        }
    }

    private void DisconnectInternal()
    {
        NamedPipeClientStream? pipe;
        CancellationTokenSource? cts;
        lock (_sessionGate)
        {
            pipe = _pipe;
            cts = _sessionCts;
            _pipe = null;
            _sessionCts = null;
            _connectedAddress = 0;
            _firstPacketTcs?.TrySetResult(false);
            _firstPacketTcs = null;
        }
        try { cts?.Cancel(); } catch { }
        try { pipe?.Dispose(); } catch { }
        try { cts?.Dispose(); } catch { }
    }

    private void SetStatus(DriverIntegrationStatus next)
    {
        if (Status == next) return;
        Status = next;
        StatusChanged?.Invoke(this, next);
    }

    public static bool TryParseBluetoothAddress(string? hex, out ulong address)
    {
        address = 0;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        string cleaned = hex.Replace(":", string.Empty, StringComparison.Ordinal)
                            .Replace("-", string.Empty, StringComparison.Ordinal)
                            .Trim();
        return ulong.TryParse(cleaned, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address) && address != 0;
    }

    private static string DescribeOpenError(int err) => err switch
    {
        AerisServicePipes.ErrorFileNotFound => "AerisService pipe not available",
        AerisServicePipes.ErrorAccessDenied => "Service identity check failed",
        AerisServicePipes.ErrorNotConnected => "No active Bluetooth ACL link",
        AerisServicePipes.ErrorBusy => "AAP channel already open by another client",
        AerisServicePipes.ErrorRefused => "AirPods refused L2CAP PSM 0x1001",
        AerisServicePipes.ErrorSemTimeout => "AirPods did not answer L2CAP open",
        _ => $"Open error {err}"
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisconnectInternal();
        _writeGate.Dispose();
    }
}

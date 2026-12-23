// Derived from WPods.Service (https://github.com/FPNDev/wpods v0.4.5) under GNU GPL-3.0.
// Adapted for Aeris 3.0.

namespace Aeris.Service;

/// <summary>
/// Pipe contract between the Aeris Bluetooth service (LocalSystem) and the per-user Aeris app.
/// Local only, message mode, ACL'd to SYSTEM, Administrators and interactive users; integers little-endian.
///
/// \\.\pipe\Aeris.Aap - one connection = one AAP channel (L2CAP PSM 0x1001) to one AirPods pair.
///   app -> service, first: "AP" + u64 Bluetooth address.
///   service -> app: 0x02 + u32 Win32 error (0 open, 1167 no ACL link, 170 already open, 1225 refused, 121 timeout);
///     the pipe closes after a nonzero reply.
///   Open: app -> service = one AAP packet per message (max 1691 bytes), or voice control 0xF1/0xF2/0xF3.
///         service -> app = 0x00 + inbound AAP packet; 0x01 + u32 error when the channel ended;
///         0x03 + u8 call audio active (1/0); 0x04 + voice link state; 0x05 + uplink voice packet.
///
/// \\.\pipe\Aeris.Mic - virtual microphone bridge (mono 48 kHz s16le PCM). One client at a time.
///   app -> service: 0x10 + u64 address + u8 flags + UTF-8 name.
///     Flags: bit 0 = AAP-reported name, bit 1 = HD voice mic, bit 2 = explicit experimental USB mic opt-in.
///     Address 0 = clear virtual mic.
///   app -> service: 0x11 + i64 airPodsSampleClock (48 kHz) + PCM s16le mono (max 65536 bytes).
///   service -> app: 0x12 + u8 captureState (0=idle, 1=capturing, 2=unavailable/not-opted-in).
///
/// \\.\pipe\Aeris.Service - service state, protocol version, and control commands.
///   service -> app: 0x20 + u8 state + UTF-8 detail. After connect and on change.
///   service -> app: 0x28 + u16 protocolVersion + UTF-8 serviceVersion. In response to 0x28.
///   app -> service: 0x21 = retry the adapter takeover after the Guard handed it back.
///   app -> service: 0x27 + u64 address + u8 (1 on, 0 off) = experimental HD Voice for that pair.
///   app -> service: 0x28 = query service protocol &amp; binary version.
/// </summary>
internal static class Protocol
{
    public const ushort CurrentVersion = 3;

    public const string AapPipe = "Aeris.Aap";
    public const string MicPipe = "Aeris.Mic";
    public const string StatusPipe = "Aeris.Service";

    public const byte AapData = 0x00;
    public const byte AapEnded = 0x01;
    public const byte AapOpenResult = 0x02;
    public const byte AapCallAudio = 0x03;
    public const byte VoiceState = 0x04;
    public const byte VoiceData = 0x05;
    public const byte VoiceControl = 0xF1;
    public const byte VoiceDownlink = 0xF2;
    public const byte VoiceSilence = 0xF3;

    public const byte MicDevice = 0x10;
    public const byte MicNameReported = 1;
    public const byte MicHdVoice = 2;
    public const byte MicExperimentalUsbOptIn = 4;
    public const byte MicPcm = 0x11;
    public const byte MicCapture = 0x12;

    public const byte Status = 0x20;
    public const byte Retry = 0x21;
    public const byte SetHdVoice = 0x27;
    public const byte VersionInfo = 0x28;

    public const int MaxAapPacket = 1691;
    public const int MaxPcm = 65536;

    public const int ErrorTimeout = 121;
    public const int ErrorBusy = 170;
    public const int ErrorNotConnected = 1167;
    public const int ErrorRefused = 1225;
}

/// <summary>Values of the 0x20 status message.</summary>
internal enum ServiceState : byte
{
    Starting = 0,
    Running = 1,
    Native = 2,
    Unsupported = 3,
    RestartRequired = 4,
}

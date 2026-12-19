// Derived from WPods.Service (https://github.com/FPNDev/wpods v0.4.5) under GNU GPL-3.0.
// Adapted for Aeris 2.0.

namespace Aeris.Service;

/// <summary>
/// Pipe contract between the Aeris Bluetooth service (LocalSystem) and the per-user Aeris app.
/// Local only, message mode, ACL'd to SYSTEM, Administrators and interactive users; integers little-endian.
///
/// \\.\pipe\Aeris.Aap - one connection = one AAP channel (L2CAP PSM 0x1001) to one AirPods pair.
///   app -> service, first: "AP" + u64 Bluetooth address.
///   service -> app: 0x02 + u32 Win32 error (0 open, 1167 no ACL link, 170 already open, 1225 refused, 121 timeout);
///     the pipe closes after a nonzero reply.
///   Open: app -> service = one AAP packet per message (max 1691 bytes).
///         service -> app = 0x00 + inbound AAP packet; 0x01 + u32 error when the channel ended (1167 link lost,
///         0 closed by the AirPods), then the pipe closes; 0x03 + u8 call audio (Hands-Free) starting or up (1) or
///         ended (0), sent before the call audio link is up, on change and on open.
///   Closing the pipe closes the channel.
///
/// \\.\pipe\Aeris.Service - service state and control commands.
///   service -> app: 0x20 + u8 state + UTF-8 detail. After connect and on change.
///   app -> service: 0x21 = retry the adapter takeover after the Guard handed it back.
/// </summary>
internal static class Protocol
{
    public const string AapPipe = "Aeris.Aap";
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

    public const byte Status = 0x20;
    public const byte Retry = 0x21;

    public const int MaxAapPacket = 1691;

    public const int ErrorTimeout = 121;
    public const int ErrorBusy = 170;
    public const int ErrorNotConnected = 1167;
    public const int ErrorRefused = 1225;
}

/// <summary>Values of the 0x20 status message.</summary>
internal enum ServiceState : byte
{
    /// <summary>Taking over the adapter.</summary>
    Starting = 0,

    /// <summary>The adapter runs through Aeris; full AAP control available.</summary>
    Running = 1,

    /// <summary>The Guard gave the adapter back to Windows' own driver after repeated failures.</summary>
    Native = 2,

    /// <summary>
    /// No adapter to take over. Detail: "not-usb" = only non-USB adapters (UART, SDIO),
    /// "none" = no adapter, "usbip-missing" = usbip-win2 not installed.
    /// </summary>
    Unsupported = 3,

    /// <summary>Waiting for system restart after usbip-win2 installation.</summary>
    RestartRequired = 4,
}

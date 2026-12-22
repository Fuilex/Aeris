// Derived from WPods.Service.MicDevice (https://github.com/FPNDev/wpods v0.4.5) under GNU GPL-3.0.
// Adapted for Aeris 3.0: uses pure managed Aeris.Audio.AdaptiveJitterBuffer (zero native DLL dependency),
// AERIS serial prefix, and strict legal USB VID/PID gating (never attaches a foreign test VID/PID by default).

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Aeris.Audio;
using Microsoft.Win32;

namespace Aeris.Service;

/// <summary>
/// Virtual USB Audio Class 1 capture device (mono 48 kHz 16-bit PCM) served over loopback USB/IP to Windows'
/// in-box usbaudio.sys driver.
/// Note (W11): Public stable releases NEVER claim a third-party or shared test USB VID/PID by default.
/// Attachment requires either a dedicated assigned VID/PID in HKLM\SOFTWARE\Aeris\Service\VirtualMicVid/Pid
/// or explicit experimental opt-in (AllowExperimentalVirtualUsbMic = 1 + app opt-in flag).
/// </summary>
internal sealed class MicDevice
{
    private const int Rate = 48000;
    private const short MinVolume = -60 * 256;

    private readonly Dictionary<byte, byte[]> _strings = [];
    private readonly Lock _pcmLock = new();
    private readonly AdaptiveJitterBuffer _jitter = new(initialDelayMs: 45, minDelayMs: 20, maxDelayMs: 140);
    private volatile bool _capturing;
    private int _peakIn;
    private int _peakOut;
    private volatile bool _muted;
    private short _volume;
    private volatile float _gain = 1f;
    private byte _configuration;
    private byte _alt;
    private short[] _pullScratch = new short[1024];

    public MicDevice(ulong address, string name, bool hd, ushort vid, ushort pid)
    {
        Address = address;
        Name = name;
        Hd = hd;
        Vid = vid;
        Pid = pid;
        Serial = SerialOf(address);
        Product = (hd ? "HD, " : "A2DP, ") + (name.Length > 100 ? name[..100] : name);
        Device =
        [
            18, 0x01, 0x10, 0x01, 0x00, 0x00, 0x00, 64,
            unchecked((byte)vid), (byte)(vid >> 8),
            unchecked((byte)pid), (byte)(pid >> 8),
            0x00, 0x01, 1, 2, 3, 1
        ];
        _strings[0] = UsbIp.EnglishLanguages;
        _strings[1] = UsbIp.StringDescriptor("Aeris");
        _strings[2] = UsbIp.StringDescriptor(Product);
        _strings[3] = UsbIp.StringDescriptor(Serial);
        _strings[4] = UsbIp.StringDescriptor("Headset");

        var b = new List<byte>();
        void A(params byte[] x) => b.AddRange(x);
        A(9, 0x02, 0, 0, 2, 1, 0, 0x80, 50);                        // configuration: 2 interfaces, bus powered
        A(9, 0x04, 0, 0, 0, 0x01, 0x01, 0x00, 0);                    // AC interface 0
        A(9, 0x24, 0x01, 0x00, 0x01, 39, 0, 1, 1);                   // AC header, wTotalLength 39, AS interface 1
        A(12, 0x24, 0x02, 1, 0x01, 0x02, 0, 1, 0x00, 0x00, 0, 4);    // input terminal 1: microphone, mono, iTerminal 4
        A(9, 0x24, 0x03, 3, 0x01, 0x01, 0, 2, 0);                    // output terminal 3: USB streaming, source FU 2
        A(9, 0x24, 0x06, 2, 1, 1, 0x03, 0x00, 0);                    // feature unit 2: mute + volume, source IT 1
        A(9, 0x04, 1, 0, 0, 0x01, 0x02, 0x00, 0);                    // AS interface 1 alt 0 (zero bandwidth)
        A(9, 0x04, 1, 1, 1, 0x01, 0x02, 0x00, 0);                    // AS interface 1 alt 1
        A(7, 0x24, 0x01, 3, 1, 0x01, 0x00);                          // AS general: terminal link 3, PCM
        A(11, 0x24, 0x02, 1, 1, 2, 16, 1, 0x80, 0xBB, 0x00);         // format type I: mono, 2 bytes, 16 bits, 48000 Hz
        A(9, 0x05, 0x81, 0x0D, 96, 0, 1, 0, 0);                      // iso IN endpoint 1, synchronous, 96 bytes every 1 ms
        A(7, 0x25, 0x01, 0x01, 0, 0, 0);                             // CS endpoint: sampling frequency control
        Config = [.. b];
        BinaryPrimitives.WriteUInt16LittleEndian(Config.AsSpan(2), (ushort)Config.Length);
    }

    public ulong Address { get; }
    public string Name { get; }
    public bool Hd { get; }
    public ushort Vid { get; }
    public ushort Pid { get; }
    public string Product { get; }
    public string Serial { get; }
    public byte[] Device { get; }
    public byte[] Config { get; }

    public event Action<bool>? CaptureChanged;
    public bool Capturing => _capturing;

    public static string SerialOf(ulong address) => $"AERIS{address:X12}";

    /// <summary>
    /// Resolves whether a virtual USB microphone may legally be attached on this host.
    /// Returns true ONLY if either a dedicated VID/PID is configured in HKLM\SOFTWARE\Aeris\Service
    /// or the user explicitly enabled AllowExperimentalVirtualUsbMic (1) AND the app passed the opt-in flag.
    /// </summary>
    public static bool TryResolveConfiguredUsbId(bool appExperimentalOptIn, out ushort vid, out ushort pid, out string reason)
    {
        vid = 0;
        pid = 0;
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(RadioDriver.StateKey);
        if (key?.GetValue("VirtualMicVid") is int configuredVid &&
            key.GetValue("VirtualMicPid") is int configuredPid &&
            configuredVid is > 0 and <= 0xFFFF &&
            configuredPid is > 0 and <= 0xFFFF)
        {
            vid = (ushort)configuredVid;
            pid = (ushort)configuredPid;
            reason = "configured-dedicated-vid-pid";
            return true;
        }

        bool hostExperimentalAllowed = key?.GetValue("AllowExperimentalVirtualUsbMic") is int v && v == 1;
        if (appExperimentalOptIn && hostExperimentalAllowed)
        {
            // Explicit local-only experimental test ID (USB-IF pid.codes test range 0x1209:0x0001) ONLY when
            // both the host administrator registry key and user experimental opt-in are enabled.
            vid = 0x1209;
            pid = 0x0001;
            reason = "experimental-local-opt-in";
            return true;
        }

        reason = "virtual-usb-mic-requires-dedicated-vid-pid-or-experimental-opt-in";
        return false;
    }

    public void Push(long position, ReadOnlySpan<byte> pcm)
    {
        if (!_capturing || pcm.Length < 2)
            return;

        ReadOnlySpan<short> samples = MemoryMarshal.Cast<byte, short>(pcm[..(pcm.Length & ~1)]);
        lock (_pcmLock)
        {
            foreach (short s in samples)
            {
                int abs = Math.Abs((int)s);
                if (abs > _peakIn) _peakIn = abs;
            }
        }
        _jitter.Push(samples, position);
    }

    public void Serve(TcpClient client)
    {
        NetworkStream s = client.GetStream();
        var write = new Lock();
        var jobs = new BlockingCollection<(uint Seq, byte[] Descriptors, int Packets, long Due)>();
        var pending = new ConcurrentDictionary<uint, bool>();

        void Send(byte[] frame)
        {
            lock (write)
            {
                s.Write(frame);
            }
        }

        var pacer = new Thread(() =>
        {
            try
            {
                foreach (var job in jobs.GetConsumingEnumerable())
                {
                    WaitUntil(job.Due);
                    if (!pending.TryRemove(job.Seq, out _))
                        continue;

                    Send(UsbIp.RetIso(job.Seq, 0, StartFrameOf(job.Packets), job.Descriptors, job.Packets, isIn: true, Fill(job.Descriptors, job.Packets)));
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // Connection closed.
            }
        }) { IsBackground = true, Name = "aeris mic iso", Priority = ThreadPriority.Highest };
        pacer.Start();

        long nextDue = 0;
        var header = new byte[48];
        try
        {
            while (true)
            {
                s.ReadExactly(header);
                uint cmd = UsbIp.U32(header, 0);
                uint seq = UsbIp.U32(header, 4);
                uint dir = UsbIp.U32(header, 12);
                uint ep = UsbIp.U32(header, 16);
                if (cmd == UsbIp.CmdUnlink)
                {
                    Send(UsbIp.RetUnlinkFrame(seq, pending.TryRemove(UsbIp.U32(header, 20), out _) ? UsbIp.ECONNRESET : 0));
                    continue;
                }
                if (cmd != UsbIp.CmdSubmit)
                    throw new IOException($"unknown USB/IP command {cmd}");

                uint length = UsbIp.U32(header, 24);
                uint packets = UsbIp.U32(header, 32);
                byte[] outData = dir == 0 && length > 0 ? new byte[length] : [];
                s.ReadExactly(outData);
                byte[] descriptors = [];
                if (packets != UsbIp.NoIso && packets > 0)
                {
                    descriptors = new byte[16 * packets];
                    s.ReadExactly(descriptors);
                }

                if (ep == 0)
                {
                    (byte[]? data, int status) = Control(header.AsSpan(40, 8), outData);
                    if (data is not null && data.Length > length)
                        data = data[..(int)length];
                    uint actual = dir == 0 ? (status == 0 ? (uint)outData.Length : 0) : (uint)(data?.Length ?? 0);
                    Send(UsbIp.Ret(seq, status, actual, dir == 1 ? data ?? [] : []));
                    continue;
                }

                if (ep == 1 && dir == 1 && descriptors.Length > 0)
                {
                    long now = Stopwatch.GetTimestamp();
                    nextDue = Math.Max(nextDue, now) + (packets * Stopwatch.Frequency / 1000);
                    pending[seq] = true;
                    jobs.Add((seq, descriptors, (int)packets, nextDue));
                    continue;
                }

                Send(UsbIp.Ret(seq, UsbIp.EPIPE, 0, []));
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or EndOfStreamException)
        {
            Log.Info("mic", $"USB/IP connection ended: {e.Message}");
        }
        finally
        {
            jobs.CompleteAdding();
            client.Dispose();
            pacer.Join(1000);
            _configuration = 0;
            SetAlt(0);
        }
    }

    private static uint StartFrameOf(int packets) => (uint)(IsoPipe.NowFrame() - packets);

    private static void WaitUntil(long due)
    {
        while (true)
        {
            long left = due - Stopwatch.GetTimestamp();
            if (left <= 0) return;
            Thread.Sleep((int)Math.Max(1, left * 1000 / Stopwatch.Frequency));
        }
    }

    private IsoResult Fill(byte[] descriptors, int packets)
    {
        var offsets = new int[packets];
        var actual = new int[packets];
        int total = 0;
        for (int i = 0; i < packets; i++)
        {
            offsets[i] = total;
            actual[i] = (int)UsbIp.U32(descriptors, (16 * i) + 4) & ~1;
            total += actual[i];
        }
        var data = new byte[total];
        if (_capturing && total > 0)
        {
            int want = total / 2;
            if (_pullScratch.Length < want)
                _pullScratch = new short[want];

            Span<short> pulled = _pullScratch.AsSpan(0, want);
            _jitter.PullInt16(pulled);
            lock (_pcmLock)
            {
                for (int i = 0; i < want; i++)
                {
                    short s = Scale(pulled[i]);
                    int abs = Math.Abs((int)s);
                    if (abs > _peakOut) _peakOut = abs;
                    BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(2 * i), s);
                }
            }
        }
        return new IsoResult(data, offsets, actual, new int[packets]);
    }

    private short Scale(short s) => _muted ? (short)0 : _gain == 1f ? s : (short)Math.Clamp((int)(s * _gain), short.MinValue, short.MaxValue);

    private (byte[]? Data, int Status) Control(ReadOnlySpan<byte> setup, byte[] outData)
    {
        byte rt = setup[0];
        byte req = setup[1];
        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(setup[2..]);
        ushort index = BinaryPrimitives.ReadUInt16LittleEndian(setup[4..]);
        if ((rt & 0x60) == 0)
        {
            switch (req)
            {
                case 0x06:
                    int type = value >> 8;
                    if (type == 1) return (Device, 0);
                    if (type == 2) return (Config, 0);
                    return type == 3 && _strings.TryGetValue((byte)value, out byte[]? str) ? (str, 0) : (null, UsbIp.EPIPE);
                case 0x05:
                    return (null, 0);
                case 0x09:
                    _configuration = (byte)value;
                    SetAlt(0);
                    return (null, 0);
                case 0x08:
                    return ([_configuration], 0);
                case 0x0B:
                    if (index == 1) { SetAlt((byte)value); return (null, 0); }
                    return index == 0 && value == 0 ? (null, 0) : (null, UsbIp.EPIPE);
                case 0x0A:
                    return ([index == 1 ? _alt : (byte)0], 0);
                case 0x00:
                    return ([0, 0], 0);
                case 0x01:
                case 0x03:
                    return (null, 0);
                default:
                    return (null, UsbIp.EPIPE);
            }
        }

        int recipient = rt & 0x1F;
        if (recipient == 0x02 && (value >> 8) == 0x01 && (byte)index == 0x81)
        {
            if (req == 0x01)
            {
                int rate = outData.Length >= 3 ? outData[0] | (outData[1] << 8) | (outData[2] << 16) : 0;
                return rate is Rate or 0 ? (null, 0) : (null, UsbIp.EPIPE);
            }
            if (req is 0x81 or 0x82 or 0x83) return ([0x80, 0xBB, 0x00], 0);
            if (req == 0x84) return ([1, 0, 0], 0);
        }

        if (recipient == 0x01 && (index >> 8) == 2)
        {
            int selector = value >> 8;
            if (selector == 1)
            {
                if (req == 0x01 && outData.Length >= 1)
                    _muted = outData[0] != 0;
                return req == 0x01 ? (null, 0) : ([_muted ? (byte)1 : (byte)0], 0);
            }
            if (selector == 2)
            {
                if (req == 0x01 && outData.Length >= 2)
                {
                    _volume = Math.Clamp(BinaryPrimitives.ReadInt16LittleEndian(outData), MinVolume, (short)0);
                    _gain = MathF.Pow(10f, _volume / 256f / 20f);
                }
                if (req == 0x01) return (null, 0);
                short v = req switch { 0x81 => _volume, 0x82 => MinVolume, 0x84 => 256, _ => 0 };
                return ([(byte)v, (byte)(v >> 8)], 0);
            }
        }

        return (null, UsbIp.EPIPE);
    }

    private void SetAlt(byte alt)
    {
        bool was = _capturing;
        _alt = alt;
        bool now = _configuration == 1 && _alt == 1;
        if (now == was) return;

        string stats = "";
        if (now)
        {
            _jitter.Reset();
            lock (_pcmLock) _peakIn = _peakOut = 0;
        }
        else
        {
            var s = _jitter.GetStats();
            lock (_pcmLock)
            {
                stats = $": rx={s.ReceivedSamples} tx={s.SentSamples} concealed={s.ConcealedSamples} dropouts={s.Dropouts} trimmed={s.TrimmedSamples} delay={s.TargetDelayMs}ms peakIn={_peakIn} peakOut={_peakOut}";
            }
        }
        _capturing = now;
        Log.Info("mic", now ? "capture started" : "capture stopped" + stats);
        CaptureChanged?.Invoke(now);
    }

    public static void ForgetDevnodes(ushort vid, ushort pid, string serial)
    {
        string usbDevice = $@"USB\VID_{vid:X4}&PID_{pid:X4}";
        string parent = $@"{usbDevice}\{serial}";
        for (int i = 0; i < 30 && RadioDriver.IsPresent(parent); i++)
            Thread.Sleep(100);
        int removed = RadioDriver.ForgetHiddenSubtree(parent, includeRoot: true, audioOnly: false);
        Log.Info("mic", $"forgot {removed} device nodes of {parent}");
    }

    /// <summary>Forgets only AERIS-prefixed virtual mic devnodes so no foreign devices are ever touched.</summary>
    public static void ForgetAllAerisDevnodes(ushort vid, ushort pid)
    {
        string usbDevice = $@"USB\VID_{vid:X4}&PID_{pid:X4}";
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + usbDevice);
        foreach (string serial in key?.GetSubKeyNames() ?? [])
        {
            if (serial.StartsWith("AERIS", StringComparison.OrdinalIgnoreCase))
            {
                RadioDriver.ForgetHiddenSubtree($@"{usbDevice}\{serial}", includeRoot: true, audioOnly: false);
            }
        }
    }
}

// Derived from WPods.Core.ServicePipes (https://github.com/FPNDev/wpods v0.4.5) under GNU GPL-3.0.
// Adapted for Aeris 2.0.

using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Aeris.Core.Models;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Aeris.Windows.Services;

/// <summary>Client side of the AerisService named pipes: local, message mode, server PID verified against SCM.</summary>
public static partial class AerisServicePipes
{
    public const string ServiceName = "AerisService";
    public const string StateRegistryKey = @"SOFTWARE\Aeris\Service";

    public const ushort ExpectedProtocolVersion = 3;

    public const string AapPipe = "Aeris.Aap";
    public const string MicPipe = "Aeris.Mic";
    public const string ServicePipe = "Aeris.Service";

    public const byte AapPacket = 0x00;
    public const byte AapEnded = 0x01;
    private const byte AapOpenReply = 0x02;
    public const byte AapCallAudio = 0x03;
    public const byte VoiceStateMessage = 0x04;
    public const byte VoiceDataMessage = 0x05;
    public const byte VoiceControlMessage = 0xF1;
    public const byte VoiceDownlinkMessage = 0xF2;
    public const byte VoiceSilenceMessage = 0xF3;

    public const byte MicDeviceMessage = 0x10;
    public const byte MicFlagNameReported = 1;
    public const byte MicFlagHdVoice = 2;
    public const byte MicFlagExperimentalUsbOptIn = 4;
    public const byte MicPcmMessage = 0x11;
    public const byte MicCaptureMessage = 0x12;

    public const byte ServiceStateMessage = 0x20;
    public const byte ServiceRetryMessage = 0x21;
    public const byte ServiceSetHdVoiceMessage = 0x27;
    public const byte ServiceVersionMessage = 0x28;

    public const int ErrorSuccess = 0;
    public const int ErrorFileNotFound = 2;
    public const int ErrorAccessDenied = 5;
    public const int ErrorInvalidData = 13;
    public const int ErrorBrokenPipe = 109;
    public const int ErrorSemTimeout = 121;
    public const int ErrorBusy = 170;
    public const int ErrorPipeBusy = 231;
    public const int ErrorNotConnected = 1167;
    public const int ErrorRefused = 1225;

    // Read/write data and attributes plus SYNCHRONIZE: matches the pipe ACL granted to interactive users.
    private const uint PipeAccess = 0x00100183;
    private const uint OpenExisting = 3;
    // SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION prevents impersonation if another process squats the pipe name.
    private const uint FileFlagOverlapped = 0x40000000 | 0x00100000 | 0x00010000;
    private const uint BusyWaitMs = 2000;
    private static readonly TimeSpan AapReplyTimeout = TimeSpan.FromSeconds(15);

    public static bool IsPipeAvailable(string name)
    {
        string path = @"\\.\pipe\" + name;
        if (WaitNamedPipe(path, 1))
            return true;
        int err = Marshal.GetLastPInvokeError();
        // ERROR_SEM_TIMEOUT (121) means the pipe exists (just no idle wait slot within 1 ms)
        return err == ErrorSemTimeout;
    }

    /// <summary>Opens the named pipe in message mode and verifies the server PID belongs to AerisService.</summary>
    public static NamedPipeClientStream? Connect(string name, out int error)
    {
        string path = @"\\.\pipe\" + name;
        SafePipeHandle handle = CreateFile(path, PipeAccess, 0, 0, OpenExisting, FileFlagOverlapped, 0);
        error = handle.IsInvalid ? Marshal.GetLastPInvokeError() : ErrorSuccess;
        if (error == ErrorPipeBusy && WaitNamedPipe(path, BusyWaitMs))
        {
            handle.Dispose();
            handle = CreateFile(path, PipeAccess, 0, 0, OpenExisting, FileFlagOverlapped, 0);
            error = handle.IsInvalid ? Marshal.GetLastPInvokeError() : ErrorSuccess;
        }
        if (error == ErrorSuccess && !FromService(handle, out string fromErr))
        {
            AerisClientLog.Info("pipe", $"Connect({name}) rejected by FromService: {fromErr}");
            error = ErrorAccessDenied;
        }
        if (error != ErrorSuccess)
        {
            handle.Dispose();
            return null;
        }

        var pipe = new NamedPipeClientStream(PipeDirection.InOut, isAsync: true, isConnected: true, handle);
        try
        {
            pipe.ReadMode = PipeTransmissionMode.Message;
            return pipe;
        }
        catch (Exception e)
        {
            AerisClientLog.Info("pipe", $"Connect({name}) ReadMode failed: {e.GetType().Name} {e.Message}");
            pipe.Dispose();
            error = e.HResult & 0xFFFF;
            if (error == 0) error = ErrorAccessDenied;
            return null;
        }
    }

    /// <summary>
    /// Opens an AAP channel (L2CAP PSM 0x1001) to <paramref name="address"/> through AerisService.
    /// Error codes: 0 = open, 1167 = no ACL link, 170 = already open, 1225 = refused, 121 = timeout.
    /// </summary>
    public static NamedPipeClientStream? OpenAap(ulong address, out int error)
    {
        if (Connect(AapPipe, out error) is not { } pipe)
        {
            return null;
        }

        try
        {
            Span<byte> hello = stackalloc byte[10];
            hello[0] = (byte)'A';
            hello[1] = (byte)'P';
            BinaryPrimitives.WriteUInt64LittleEndian(hello[2..], address);
            pipe.Write(hello);

            byte[] reply = new byte[16];
            using var timeout = new CancellationTokenSource(AapReplyTimeout);
            int count = pipe.ReadAsync(reply, timeout.Token).AsTask().GetAwaiter().GetResult();
            error = count == 0
                ? ErrorBrokenPipe
                : count == 5 && reply[0] == AapOpenReply
                    ? BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(1))
                    : ErrorInvalidData;
        }
        catch (OperationCanceledException)
        {
            error = ErrorSemTimeout;
        }
        catch (IOException e)
        {
            error = e.HResult & 0xFFFF;
        }

        if (error == ErrorSuccess)
        {
            return pipe;
        }

        pipe.Dispose();
        return null;
    }

    /// <summary>Reads one full message from a message-mode pipe; returns 0 on EOF.</summary>
    public static async Task<int> ReadMessageAsync(PipeStream pipe, byte[] buffer, CancellationToken ct)
    {
        int total = 0;
        do
        {
            if (total == buffer.Length)
            {
                throw new InvalidDataException("Pipe message exceeds buffer");
            }
            int n = await pipe.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (n == 0)
            {
                return 0;
            }
            total += n;
        }
        while (!pipe.IsMessageComplete);
        return total;
    }

    /// <summary>Sends 0x27 SetHdVoice over Aeris.Service pipe for a specific pair.</summary>
    public static bool SendSetHdVoice(ulong address, bool enabled)
    {
        using var pipe = Connect(ServicePipe, out _);
        if (pipe is null) return false;
        try
        {
            Span<byte> msg = stackalloc byte[10];
            msg[0] = ServiceSetHdVoiceMessage;
            BinaryPrimitives.WriteUInt64LittleEndian(msg[1..9], address);
            msg[9] = enabled ? (byte)1 : (byte)0;
            pipe.Write(msg);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Queries the running service's protocol version and binary version (0x28).</summary>
    public static (bool Ok, ushort ProtocolVersion, string ServiceVersion) QueryServiceVersion()
    {
        using var pipe = Connect(ServicePipe, out _);
        if (pipe is null) return (false, 0, string.Empty);
        try
        {
            pipe.Write([ServiceVersionMessage]);
            byte[] buf = new byte[128];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            // Drain initial 0x20 status if it arrives first
            for (int i = 0; i < 3; i++)
            {
                int n = ReadMessageAsync(pipe, buf, cts.Token).GetAwaiter().GetResult();
                if (n <= 0) break;
                if (buf[0] == ServiceVersionMessage && n >= 3)
                {
                    ushort proto = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(1, 2));
                    string ver = n > 3 ? System.Text.Encoding.UTF8.GetString(buf, 3, n - 3) : string.Empty;
                    return (true, proto, ver);
                }
            }
            return (false, 0, string.Empty);
        }
        catch
        {
            return (false, 0, string.Empty);
        }
    }

    /// <summary>Inspects SCM and registry without elevated privileges to classify offline AerisService state.</summary>
    public static AerisServiceStatus QueryOfflineServiceStatus()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(StateRegistryKey);
            if (key?.GetValue("WaitsForRestart") is int w && w == 1)
            {
                return AerisServiceStatus.RestartRequired;
            }
        }
        catch
        {
            // Ignore registry errors.
        }

        nint scm = OpenSCManager(null, null, 0x0001 /* SC_MANAGER_CONNECT */);
        if (scm == 0)
        {
            return AerisServiceStatus.NotInstalled;
        }

        try
        {
            nint svc = OpenService(scm, ServiceName, 0x0004 /* SERVICE_QUERY_STATUS */);
            if (svc == 0)
            {
                return AerisServiceStatus.NotInstalled;
            }
            try
            {
                unsafe
                {
                    uint* status = stackalloc uint[9];
                    if (QueryServiceStatusEx(svc, 0, (byte*)status, 9 * sizeof(uint), out _))
                    {
                        uint currentState = status[1];
                        return currentState switch
                        {
                            2 or 3 => AerisServiceStatus.Starting, // START_PENDING / STOP_PENDING
                            4 => AerisServiceStatus.Starting,      // RUNNING (pipe connecting)
                            _ => AerisServiceStatus.Stopped
                        };
                    }
                }
                return AerisServiceStatus.Stopped;
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static unsafe bool FromService(SafePipeHandle pipe, out string reason)
    {
        reason = string.Empty;
        if (!GetNamedPipeServerProcessId(pipe, out uint server))
        {
            reason = $"GetNamedPipeServerProcessId err={Marshal.GetLastPInvokeError()}";
            return false;
        }
        nint scm = OpenSCManager(null, null, 0x0001);
        if (scm == 0)
        {
            reason = $"OpenSCManager err={Marshal.GetLastPInvokeError()}";
            return false;
        }
        try
        {
            nint service = OpenService(scm, ServiceName, 0x0004);
            if (service == 0)
            {
                reason = $"OpenService err={Marshal.GetLastPInvokeError()}";
                return false;
            }
            try
            {
                uint* status = stackalloc uint[9];
                if (!QueryServiceStatusEx(service, 0, (byte*)status, 9 * sizeof(uint), out _))
                {
                    reason = $"QueryServiceStatusEx err={Marshal.GetLastPInvokeError()}";
                    return false;
                }
                if (status[7] != server)
                {
                    reason = $"PID mismatch pipeServer={server} scmPid={status[7]} state={status[1]}";
                    return false;
                }
                return true;
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenSCManager(string? machine, string? database, uint access);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenService(nint scm, string name, uint access);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryServiceStatusEx(nint service, int level, byte* buffer, uint size, out uint needed);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(nint handle);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafePipeHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "WaitNamedPipeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WaitNamedPipe(string name, uint timeoutMs);
}

// Aeris 2.0 — Background monitor for AerisService status pipe (\\.\pipe\Aeris.Service).
// Licensed under GNU GPL-3.0.

using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Aeris.Core.Models;
using Microsoft.Win32;

namespace Aeris.Windows.Services;

public sealed record AerisServiceDiagnostics(
    AerisServiceStatus ServiceStatus,
    string ServiceDetail,
    string AdapterInstanceId,
    string AdapterFriendlyName,
    string OriginalDriverInf,
    bool IsUsbIpInstalled,
    bool IsGuardTripped,
    bool WaitsForRestart,
    bool IsAapChannelConnected,
    string LastAapError,
    string ServiceLogPath);

/// <summary>
/// Maintains a lightweight event-driven connection to \\.\pipe\Aeris.Service to track
/// AerisService health, trigger retries after Guard trips, and locate Aeris.Recovery.exe.
/// </summary>
public sealed class AerisServiceMonitor : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly object _pipeGate = new();
    private NamedPipeClientStream? _pipe;
    private Task? _loopTask;
    private bool _disposed;

    public AerisServiceStatus Status { get; private set; } = AerisServiceStatus.NotInstalled;
    public string Detail { get; private set; } = string.Empty;
    public int LastConnectError { get; private set; }

    public event EventHandler<(AerisServiceStatus Status, string Detail)>? StatusChanged;

    public void NotifyConfirmedRunning()
    {
        if (_disposed) return;
        if (Status != AerisServiceStatus.Running)
        {
            UpdateStatus(AerisServiceStatus.Running, string.Empty);
        }
    }

    public void Start()
    {
        if (_loopTask is not null || _disposed) return;
        UpdateStatus(AerisServicePipes.QueryOfflineServiceStatus(), string.Empty);
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public bool SendRetry()
    {
        lock (_pipeGate)
        {
            if (_pipe is null || !_pipe.IsConnected)
                return false;

            try
            {
                _pipe.Write([AerisServicePipes.ServiceRetryMessage]);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        byte[] buffer = new byte[4096];

        while (!ct.IsCancellationRequested)
        {
            NamedPipeClientStream? pipe = null;
            int connectErr = 0;
            try
            {
                pipe = AerisServicePipes.Connect(AerisServicePipes.ServicePipe, out connectErr);
                LastConnectError = connectErr;
            }
            catch
            {
                LastConnectError = -1;
                pipe = null;
            }

            if (pipe is null)
            {
                var offline = AerisServicePipes.QueryOfflineServiceStatus();
                AerisClientLog.Info("svc", $"ServicePipe connect failed err={connectErr}, offline={offline}");
                UpdateStatus(offline, string.Empty);
                try
                {
                    int retryMs = offline == AerisServiceStatus.Starting ? 1000 : 2500;
                    await Task.Delay(retryMs, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                continue;
            }

            lock (_pipeGate)
            {
                _pipe = pipe;
            }

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    int n = await AerisServicePipes.ReadMessageAsync(pipe, buffer, ct).ConfigureAwait(false);
                    if (n == 0) break;

                    if (buffer[0] == AerisServicePipes.ServiceStateMessage && n >= 2)
                    {
                        AerisServiceStatus mapped = buffer[1] switch
                        {
                            0 => AerisServiceStatus.Starting,
                            1 => AerisServiceStatus.Running,
                            2 => AerisServiceStatus.NativeGuard,
                            3 => AerisServiceStatus.Unsupported,
                            4 => AerisServiceStatus.RestartRequired,
                            _ => AerisServiceStatus.Starting
                        };
                        string detail = n > 2 ? Encoding.UTF8.GetString(buffer, 2, n - 2) : string.Empty;
                        UpdateStatus(mapped, detail);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception)
            {
                // Service restarted, stopped, or transient pipe error; reconnect cleanly on next iteration.
            }
            finally
            {
                lock (_pipeGate)
                {
                    if (ReferenceEquals(_pipe, pipe))
                        _pipe = null;
                }
                try { pipe.Dispose(); } catch { }
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1200), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void UpdateStatus(AerisServiceStatus next, string detail)
    {
        if (Status == next && string.Equals(Detail, detail, StringComparison.Ordinal))
            return;

        Status = next;
        Detail = detail;
        AerisClientLog.Info("svc", $"Status -> {next} ({detail})");
        StatusChanged?.Invoke(this, (next, detail));
    }

    public AerisServiceDiagnostics GetDiagnostics(bool aapConnected, string lastAapError)
    {
        string adapterId = string.Empty;
        string friendly = string.Empty;
        string inf = string.Empty;
        bool guardTripped = false;
        bool waitsForRestart = false;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(AerisServicePipes.StateRegistryKey);
            adapterId = key?.GetValue("RadioInstanceId") as string ?? string.Empty;
            guardTripped = key?.GetValue("GuardTripped") is int g && g == 1;
            waitsForRestart = key?.GetValue("WaitsForRestart") is int w && w == 1;
        }
        catch
        {
            // Ignore.
        }

        try
        {
            string backupPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Aeris", "original-adapter.json");
            if (File.Exists(backupPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(backupPath));
                var root = doc.RootElement;
                if (string.IsNullOrWhiteSpace(adapterId) && root.TryGetProperty("InstanceId", out var idEl))
                    adapterId = idEl.GetString() ?? string.Empty;
                if (root.TryGetProperty("FriendlyName", out var fEl))
                    friendly = fEl.GetString() ?? string.Empty;
                if (root.TryGetProperty("InfName", out var iEl))
                    inf = iEl.GetString() ?? string.Empty;
            }
        }
        catch
        {
            // Ignore.
        }

        bool usbipInstalled = File.Exists(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "USBip", "usbip.exe"));

        string logPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Aeris", "logs", "service.log");

        return new AerisServiceDiagnostics(
            ServiceStatus: Status,
            ServiceDetail: Detail,
            AdapterInstanceId: adapterId,
            AdapterFriendlyName: friendly,
            OriginalDriverInf: inf,
            IsUsbIpInstalled: usbipInstalled,
            IsGuardTripped: guardTripped,
            WaitsForRestart: waitsForRestart,
            IsAapChannelConnected: aapConnected,
            LastAapError: lastAapError,
            ServiceLogPath: logPath);
    }

    public static string? FindRecoveryUtilityPath()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "service", "Aeris.Recovery.exe"),
            Path.Combine(baseDir, "Aeris.Recovery.exe"),
            Path.Combine(Directory.GetParent(baseDir.TrimEnd(Path.DirectorySeparatorChar))?.FullName ?? baseDir, "service", "Aeris.Recovery.exe")
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    public static bool LaunchRecoveryUtility()
    {
        string? exe = FindRecoveryUtilityPath();
        if (exe is null) return false;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        lock (_pipeGate)
        {
            _pipe?.Dispose();
            _pipe = null;
        }
        _cts.Dispose();
    }
}

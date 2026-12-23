using System.Text.Json;
using Aeris.Core.Models;

namespace Aeris.Core.Services;

public static class AerisCliExitCodes
{
    public const int Success = 0;
    public const int AppNotRunning = 1;
    public const int InvalidArguments = 2;
    public const int DeviceNotConnected = 3;
    public const int CommandFailed = 4;
    public const int Timeout = 5;
}

public sealed record AerisIpcRequest(
    int SchemaVersion,
    string Command,
    string[] Args);

public sealed record AerisIpcResponse(
    int SchemaVersion,
    int ExitCode,
    bool Ok,
    string Message,
    JsonElement? Data = null);

public sealed record ObsExportOptions(
    bool IncludeDeviceName = true,
    bool IncludeListeningMode = true,
    bool IncludeBattery = true,
    bool IncludeMicMute = false);

/// <summary>
/// Shared local IPC protocol contract (JSON schema v1) for aeris-cli, Stream Deck, PowerToys, and OBS (A23).
/// Security &amp; privacy: strictly scoped to the current user SID pipe; zero arbitrary command execution;
/// OBS exports never include MAC addresses, serial numbers, or health/HR readings.
/// </summary>
public static class AerisIpcProtocol
{
    public const int SchemaVersion = 1;

    public static string GetUserScopedPipeName(string userSid)
    {
        string safe = string.Concat((userSid ?? "local").Where(c => char.IsLetterOrDigit(c) || c == '-'));
        return $"Aeris.Ipc.{safe}";
    }

    public static readonly HashSet<string> AllowedCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "status",
        "devices",
        "mode",
        "profile",
        "eq",
        "conversation",
        "battery",
        "mic",
        "automation",
        "restore"
    };

    public static bool IsAllowedCommand(string? command) =>
        !string.IsNullOrWhiteSpace(command) && AllowedCommands.Contains(command.Trim());

    /// <summary>Formats sanitized selected fields for OBS text/JSON overlays (never includes MAC/serial/HR).</summary>
    public static string FormatObsStatusText(AirPodsDeviceState state, bool micMuted, ObsExportOptions opts)
    {
        var parts = new List<string>();
        if (opts.IncludeDeviceName)
            parts.Add(string.IsNullOrWhiteSpace(state.FriendlyName) ? "AirPods" : state.FriendlyName);
        if (opts.IncludeListeningMode && state.EffectiveListeningMode.HasValue)
            parts.Add(state.EffectiveListeningMode.Value.ToString());
        if (opts.IncludeBattery)
        {
            if (state.Battery.SinglePercent.HasValue)
                parts.Add($"{state.Battery.SinglePercent}%");
            else if (state.Battery.LeftPercent.HasValue || state.Battery.RightPercent.HasValue)
                parts.Add($"L:{state.Battery.LeftPercent?.ToString() ?? "-"}% R:{state.Battery.RightPercent?.ToString() ?? "-"}%");
        }
        if (opts.IncludeMicMute)
            parts.Add(micMuted ? "Mic: Muted" : "Mic: Live");
        return string.Join(" | ", parts);
    }
}

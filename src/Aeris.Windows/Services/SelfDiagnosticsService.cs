using System.Text;
using Aeris.Core.Models;
using Aeris.Core.Services;

namespace Aeris.Windows.Services;

public sealed record DiagnosticCheckItem(
    string Component,
    bool IsHealthy,
    string Detail);

public sealed record SelfDiagnosticReport(
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<DiagnosticCheckItem> Checks,
    IReadOnlyList<string> InactiveFeatureReasons,
    string SanitizedPlainText);

/// <summary>
/// Structured self-diagnostics ("Check Connection"), sanitized report export (no MACs, serials, HR, or usernames),
/// and interactive Conversation Awareness 0x4B verification helper (A25).
/// Never silently reinstalls drivers on a timer.
/// </summary>
public sealed class SelfDiagnosticsService
{
    private DateTimeOffset? _convTestStartedAtUtc;
    private long _convTestStart0x4BCount;

    public void BeginConversationVoiceTest(ConversationDuckDiagnostics current)
    {
        _convTestStartedAtUtc = DateTimeOffset.UtcNow;
        _convTestStart0x4BCount = current.Level0x4BCount;
    }

    public (bool Completed, string StatusMessage) EvaluateConversationVoiceTest(AirPodsDeviceState state, bool isEnglish)
    {
        if (!_convTestStartedAtUtc.HasValue)
            return (false, isEnglish ? "Press 'Test Voice' and say a few words." : "Нажмите «Тест голоса» и скажите пару слов.");

        var cd = state.ConversationDiagnostics;
        long deltaPackets = cd.Level0x4BCount - _convTestStart0x4BCount;
        if (deltaPackets > 0)
        {
            return (true, isEnglish
                ? $"PASS: Received {deltaPackets} live 0x4B packet(s) (last level={cd.Last0x4BLevel}, state={cd.EpisodeState}, volume={cd.LastVolumeApplyResult ?? "ok"})."
                : $"ОК: получено {deltaPackets} пак. 0x4B (уровень={cd.Last0x4BLevel}, состояние={cd.EpisodeState}, звук={cd.LastVolumeApplyResult ?? "ok"}).");
        }

        double elapsed = (DateTimeOffset.UtcNow - _convTestStartedAtUtc.Value).TotalSeconds;
        if (state.EffectiveConversationAwareness != true)
            return (false, isEnglish ? "Conversation Awareness is currently OFF on AirPods." : "Распознавание разговора сейчас выключено на AirPods.");
        if (elapsed > 10)
            return (false, isEnglish ? "No 0x4B speech packets received in 10s. Verify buds are in-ear and AAP is connected." : "За 10 сек не получено пакетов 0x4B. Проверьте, что наушники в ушах и канал AAP активен.");

        return (false, isEnglish ? $"Listening for 0x4B speech packets... ({elapsed:F0}s)" : $"Ожидание пакетов речи 0x4B... ({elapsed:F0}с)");
    }

    public SelfDiagnosticReport RunChecks(
        AirPodsDeviceState state,
        AerisServiceDiagnostics svcDiag,
        LinkQualitySnapshot link,
        MicRouteDecision micRoute,
        MicPipelineSnapshot micSnap)
    {
        var svcVer = AerisServicePipes.QueryServiceVersion();
        var checks = new List<DiagnosticCheckItem>
        {
            new("Bluetooth Radio", state.IsBluetoothEnabled, state.IsBluetoothEnabled ? "Enabled" : "Bluetooth is turned OFF"),
            new("Paired Device", state.IsPaired, state.IsPaired ? $"{state.HardwareModel} (VID=0x{state.VendorId:X4} PID=0x{state.ProductId:X4})" : "No paired Apple AirPods found"),
            new("AerisService", svcDiag.ServiceStatus == AerisServiceStatus.Running,
                $"{svcDiag.ServiceStatus} (proto={(svcVer.Ok ? $"v{svcVer.ProtocolVersion}" : "n/a")}, usbip={(svcDiag.IsUsbIpInstalled ? "installed" : "missing")})"),
            new("AAP Control Channel (PSM 0x1001)", svcDiag.IsAapChannelConnected,
                svcDiag.IsAapChannelConnected ? "Connected" : $"Disconnected ({svcDiag.LastAapError})"),
            new("Live Telemetry", state.Battery.HasAnyReading && !state.Battery.IsStale(DateTimeOffset.UtcNow),
                $"Battery src={state.Battery.Source} (step={state.Battery.PrecisionStep}%), Ear L={state.EarStateLeft} R={state.EarStateRight}"),
            new("Audio Output Path", state.IsConnected && !link.IsMonoHandsFreeWarning,
                $"{link.ActiveAudioPath}, {link.SampleRateHz} Hz, {link.Channels}ch, codec={link.CodecStatus}"),
            new("Microphone Input", micSnap.State != MicPipelineState.Problem,
                $"{micRoute.EffectiveRouteLabel} (DSP={micSnap.ActiveDspMode}, p95={micSnap.DspMetrics.P95Microseconds:F0}us)")
        };

        var reasons = new List<string>();
        var caps = DeviceCapabilitiesService.ResolveHardwareCapabilities(state.HardwareModel, state.ResolvedModel);
        if (!state.IsConnected)
            reasons.Add("Advanced controls inactive: AirPods are currently disconnected.");
        else if (!svcDiag.IsAapChannelConnected)
            reasons.Add($"Hardware commands inactive: AAP channel unavailable ({svcDiag.LastAapError}).");
        if (!caps.SupportsCustomEq)
            reasons.Add($"Custom EQ (0x63) unavailable for hardware model {state.HardwareModel}.");
        if (!caps.SupportsHeartRate)
            reasons.Add($"Heart Rate (0x17) supported only on AirPods Pro 3.");
        if (!string.IsNullOrWhiteSpace(micRoute.WarningReason))
            reasons.Add(micRoute.WarningReason!);

        // Sanitized plain text: ZERO MAC address, ZERO serial number, ZERO HR readings, ZERO user name.
        var sb = new StringBuilder();
        sb.AppendLine($"Aeris 3.0.0 Self-Diagnostic Report ({DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC)");
        sb.AppendLine($"OS: {Environment.OSVersion}");
        sb.AppendLine($"Model (HW): {state.HardwareModel} | Firmware: {state.FirmwareVersion ?? "n/a"} | Adapter: {svcDiag.AdapterFriendlyName} ({svcDiag.OriginalDriverInf})");
        foreach (var c in checks)
            sb.AppendLine($"[{(c.IsHealthy ? "OK" : "WARN")}] {c.Component}: {c.Detail}");
        if (reasons.Count > 0)
        {
            sb.AppendLine("Inactive feature reasons:");
            foreach (var r in reasons) sb.AppendLine($" - {r}");
        }
        var cd = state.ConversationDiagnostics;
        sb.AppendLine($"Conversation 0x28/0x4B: packets={cd.Level0x4BCount}, state={cd.EpisodeState}, skip={cd.LastSkipReason ?? "none"}");

        return new SelfDiagnosticReport(DateTimeOffset.UtcNow, checks, reasons, sb.ToString());
    }
}

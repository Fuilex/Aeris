using System.Text.Json;
using Aeris.Core.Models;

namespace Aeris.Core.Services;

public sealed class ExportedPairConfig
{
    public string PairLabel { get; set; } = string.Empty; // Opaque sanitized label (NEVER Bluetooth MAC!)
    public PairProfileSettings Profile { get; set; } = new();
}

public sealed class AerisConfigExportBundle
{
    public int SchemaVersion { get; set; } = ConfigPortabilityService.CurrentSchemaVersion;
    public string AppVersion { get; set; } = "3.0.0";
    public DateTimeOffset ExportedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public HotkeySettings Hotkeys { get; set; } = new();
    public List<ScenarioProfile> ScenarioProfiles { get; set; } = [];
    public List<AutomationRule> AutomationRules { get; set; } = [];
    public List<EqPreset> EqPresets { get; set; } = [];
    public List<ExportedPairConfig> PairConfigs { get; set; } = [];
}

public sealed record ConfigImportPreview(
    bool IsValid,
    string? ErrorReason,
    int BundleSchemaVersion,
    int ScenarioProfileCount,
    int AutomationRuleCount,
    int EqPresetCount,
    int PairConfigCount,
    IReadOnlyList<string> Conflicts);

/// <summary>
/// Versioned configuration export / import with conflict preview, manual pair mapping, and rollback safety (A24).
/// Strictly strips Bluetooth MAC addresses, serial numbers, pairing keys, health/HR data, and audio.
/// </summary>
public static class ConfigPortabilityService
{
    public const int CurrentSchemaVersion = 1;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static string ExportSanitizedJson(AppSettings settings, IReadOnlyList<EqPreset> eqPresets)
    {
        var bundle = new AerisConfigExportBundle
        {
            SchemaVersion = CurrentSchemaVersion,
            ExportedAtUtc = DateTimeOffset.UtcNow,
            Hotkeys = settings.Hotkeys,
            ScenarioProfiles = settings.ScenarioProfiles.ToList(),
            AutomationRules = settings.AutomationRules.Select(r => new AutomationRule
            {
                Id = r.Id,
                Name = r.Name,
                IsEnabled = r.IsEnabled,
                Priority = r.Priority,
                Trigger = r.Trigger,
                TriggerAppId = r.TriggerAppId,
                BatteryThresholdPercent = r.BatteryThresholdPercent,
                TimeStartHour = r.TimeStartHour,
                TimeEndHour = r.TimeEndHour,
                RequiredEarState = r.RequiredEarState,
                RequiredPairAddress = null, // Strip raw MAC address on export
                ExcludedApps = [.. r.ExcludedApps],
                EnterDelaySeconds = r.EnterDelaySeconds,
                ExitDelaySeconds = r.ExitDelaySeconds,
                CooldownSeconds = r.CooldownSeconds,
                TargetProfileId = r.TargetProfileId,
                SetListeningMode = r.SetListeningMode,
                SetConversationAction = r.SetConversationAction,
                RestoreOnExit = r.RestoreOnExit
            }).ToList(),
            EqPresets = eqPresets.ToList(),
            PairConfigs = settings.PerPairSettings
                .Select((kv, idx) => new ExportedPairConfig
                {
                    PairLabel = !string.IsNullOrWhiteSpace(kv.Value.CustomAlias)
                        ? kv.Value.CustomAlias!
                        : $"AirPods Pair #{idx + 1}",
                    Profile = kv.Value
                })
                .ToList()
        };

        return JsonSerializer.Serialize(bundle, JsonOpts);
    }

    public static ConfigImportPreview PreviewImport(string json, AppSettings current)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new ConfigImportPreview(false, "Empty configuration file.", 0, 0, 0, 0, 0, []);

        AerisConfigExportBundle? bundle;
        try
        {
            bundle = JsonSerializer.Deserialize<AerisConfigExportBundle>(json, JsonOpts);
        }
        catch (JsonException ex)
        {
            return new ConfigImportPreview(false, $"Corrupted JSON: {ex.Message}", 0, 0, 0, 0, 0, []);
        }

        if (bundle is null)
            return new ConfigImportPreview(false, "Invalid bundle payload.", 0, 0, 0, 0, 0, []);

        if (bundle.SchemaVersion <= 0 || bundle.SchemaVersion > CurrentSchemaVersion)
            return new ConfigImportPreview(false, $"Unsupported config schema version v{bundle.SchemaVersion} (max supported v{CurrentSchemaVersion}).", bundle.SchemaVersion, 0, 0, 0, 0, []);

        var conflicts = new List<string>();
        foreach (var p in bundle.ScenarioProfiles)
        {
            if (current.ScenarioProfiles.Any(e => string.Equals(e.Id, p.Id, StringComparison.OrdinalIgnoreCase)))
                conflicts.Add($"Scenario profile '{p.Name}' already exists (will be updated).");
        }
        foreach (var r in bundle.AutomationRules)
        {
            if (current.AutomationRules.Any(e => string.Equals(e.Id, r.Id, StringComparison.OrdinalIgnoreCase)))
                conflicts.Add($"Automation rule '{r.Name}' already exists (will be updated).");
        }

        return new ConfigImportPreview(
            true,
            null,
            bundle.SchemaVersion,
            bundle.ScenarioProfiles.Count,
            bundle.AutomationRules.Count,
            bundle.EqPresets.Count,
            bundle.PairConfigs.Count,
            conflicts);
    }

    /// <summary>
    /// Applies a verified import bundle onto <paramref name="target"/> and returns a JSON rollback backup of the prior state.
    /// </summary>
    public static bool TryApplyImport(
        string json,
        AppSettings target,
        IReadOnlyDictionary<string, string>? pairLabelToLocalAddressMap,
        out string rollbackBackupJson,
        out List<EqPreset> importedPresets,
        out string? error)
    {
        rollbackBackupJson = ExportSanitizedJson(target, []);
        importedPresets = [];
        var preview = PreviewImport(json, target);
        if (!preview.IsValid)
        {
            error = preview.ErrorReason;
            return false;
        }

        var bundle = JsonSerializer.Deserialize<AerisConfigExportBundle>(json, JsonOpts)!;
        target.Hotkeys = bundle.Hotkeys ?? target.Hotkeys;

        foreach (var prof in bundle.ScenarioProfiles)
        {
            int idx = target.ScenarioProfiles.FindIndex(x => string.Equals(x.Id, prof.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) target.ScenarioProfiles[idx] = prof;
            else target.ScenarioProfiles.Add(prof);
        }

        foreach (var rule in bundle.AutomationRules)
        {
            int idx = target.AutomationRules.FindIndex(x => string.Equals(x.Id, rule.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) target.AutomationRules[idx] = rule;
            else target.AutomationRules.Add(rule);
        }

        if (pairLabelToLocalAddressMap is not null)
        {
            foreach (var pc in bundle.PairConfigs)
            {
                if (pairLabelToLocalAddressMap.TryGetValue(pc.PairLabel, out string? localAddr) &&
                    !string.IsNullOrWhiteSpace(localAddr))
                {
                    target.PerPairSettings[AppSettings.NormalizePairKey(localAddr)] = pc.Profile;
                }
            }
        }

        importedPresets = bundle.EqPresets;
        error = null;
        return true;
    }
}

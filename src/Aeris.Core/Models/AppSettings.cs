namespace Aeris.Core.Models;

public sealed class DeviceVisualOverride
{
    public AirPodsModel? Model { get; set; }
    public AirPodsColor? Color { get; set; }
}

public sealed class HotkeySettings
{
    public string CycleListeningMode { get; set; } = "Ctrl+Alt+N";
    public string ToggleMute { get; set; } = "Ctrl+Alt+M";
    public string ToggleConnect { get; set; } = "Ctrl+Alt+C";
    public bool PlayConfirmationSound { get; set; } = true;
    public bool ShowHotkeyToast { get; set; } = true;

    /// <summary>
    /// Extended per-action shortcut map keyed by <see cref="HotkeyActionKind"/> name.
    /// Legacy top-level properties remain synced for backwards compatibility on upgrade.
    /// </summary>
    public Dictionary<string, string> Actions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string GetGesture(HotkeyActionKind action)
    {
        if (Actions.TryGetValue(action.ToString(), out var g))
            return g ?? string.Empty;

        return action switch
        {
            HotkeyActionKind.CycleListeningMode => CycleListeningMode ?? string.Empty,
            HotkeyActionKind.ToggleMute => ToggleMute ?? string.Empty,
            HotkeyActionKind.ToggleConnect => ToggleConnect ?? string.Empty,
            _ => string.Empty
        };
    }

    public void SetGesture(HotkeyActionKind action, string? gesture)
    {
        string normalized = (gesture ?? string.Empty).Trim();
        Actions[action.ToString()] = normalized;
        if (action == HotkeyActionKind.CycleListeningMode) CycleListeningMode = normalized;
        else if (action == HotkeyActionKind.ToggleMute) ToggleMute = normalized;
        else if (action == HotkeyActionKind.ToggleConnect) ToggleConnect = normalized;
    }

    public Dictionary<HotkeyActionKind, string> GetAllActiveGestures()
    {
        var map = new Dictionary<HotkeyActionKind, string>();
        foreach (HotkeyActionKind kind in Enum.GetValues<HotkeyActionKind>())
        {
            string g = GetGesture(kind);
            if (!string.IsNullOrWhiteSpace(g))
                map[kind] = g;
        }
        return map;
    }
}

public enum MicRoutingMode
{
    Auto = 0,
    HandsFreeNative = 1,
    VirtualMicExperimental = 2,
    ExternalMic = 3
}

public enum MicDspModePreference
{
    Raw = 0,
    Standard = 1,
    VoiceIsolation = 2,
    WideSpectrum = 3
}

public sealed class MixerSourcePreference
{
    public string DeviceId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsOutputLoopback { get; set; }
    public bool Enabled { get; set; }
    public float Gain01 { get; set; } = 0.15f;
    public bool Muted { get; set; }
    public bool Solo { get; set; }
}

public sealed class PairProfileSettings
{
    public bool ConversationWindowsDuckingEnabled { get; set; } = true;
    /// <summary>Residual volume percent (10..90, default 30 => 60% -> 18%).</summary>
    public int ConversationDuckLevelPercent { get; set; } = 30;
    public int ConversationDuckRampMs { get; set; } = 200;
    public int ConversationRestoreRampMs { get; set; } = 450;
    public int ConversationQuietRestoreMs { get; set; } = 2000;
    public ConversationActionMode ConversationActionMode { get; set; } = ConversationActionMode.DuckAllMedia;
    public int ConversationLongSpeechPauseSeconds { get; set; } = 0;
    public List<string> ConversationTargetApps { get; set; } = [];
    public List<string> ConversationExcludedApps { get; set; } = ["discord", "ms-teams", "teams", "zoom", "skype", "slack", "telegram"];

    public EarPauseMode EarPauseMode { get; set; } = EarPauseMode.OnBothBudsRemoved;
    public PreferredBudSide EarPausePreferredBud { get; set; } = PreferredBudSide.Either;
    public int EarPauseDebounceMs { get; set; } = 600;
    public int EarResumeWindowSeconds { get; set; } = 15;

    public bool? AllowOffMode { get; set; }
    public string? CustomAlias { get; set; }
    public bool Pinned { get; set; }
    public bool SuppressAutoReconnect { get; set; }

    // Stage 4 (W11-W17) per-pair audio & microphone settings
    public MicRoutingMode MicRoutingMode { get; set; } = MicRoutingMode.Auto;
    public string? ExternalMicDeviceId { get; set; }
    public bool DisableWindowsHandsFree { get; set; } = false;
    public bool VirtualMicExperimentalOptIn { get; set; } = false;
    public MicDspModePreference MicDspMode { get; set; } = MicDspModePreference.Standard;
    public bool MicHighPassFilter { get; set; } = true;
    public bool MicBackgroundSuppression { get; set; } = true;
    public bool MicAutoLevelAgc { get; set; } = true;
    public bool MicPeakLimiter { get; set; } = true;
    public bool MicFullRangePresence { get; set; } = false;
    public float MicSuppressionStrength { get; set; } = 0.65f;
    public bool LowAudioLatencyEnabled { get; set; } = false;
    public bool LowMicLatencyEnabled { get; set; } = false;
    public int LowMicLatencyTimeoutMinutes { get; set; } = 30;
    public bool HdVoiceExperimentalEnabled { get; set; } = false;
    public bool AudioMixerEnabled { get; set; } = false;
    public List<MixerSourcePreference> AudioMixerSources { get; set; } = [];
}

public sealed class AppSettings
{
    public string Language { get; set; } = "ru";
    public AppThemePreference Theme { get; set; } = AppThemePreference.System;
    public bool AutoStart { get; set; }
    public bool StartMinimized { get; set; } = false;
    public bool HasCompletedOnboarding { get; set; } = false;
    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.Stable;
    public bool AutoCheckUpdates { get; set; } = false;

    public bool EnableTransparency { get; set; } = false;
    public bool EnableBackgroundBlur { get; set; } = true;
    public double BlurIntensity { get; set; } = 0.85;
    /// <summary>Liquid Glass style: "clear" (more transparent) or "tinted" (higher opacity & contrast).</summary>
    public string GlassLook { get; set; } = "clear";
    /// <summary>Liquid Glass effect transparency [0.0 = dense .. 1.0 = crystal clear].</summary>
    public double GlassOpacity { get; set; } = 0.65;
    public bool AnimatedBackground { get; set; } = true;
    public string BackgroundStyle { get; set; } = "obsidian";
    public string BackgroundTintHex { get; set; } = string.Empty;
    public string AccentColorHex { get; set; } = "#0A84FF";
    public bool SmoothScrolling { get; set; } = true;
    public bool ReduceMotion { get; set; }
    public bool MacOsWindowStyle { get; set; } = false;
    public bool ShowConnectionPopup { get; set; } = true;
    public bool ShowCaseOpenPopup { get; set; } = true;
    public int CaseOpenPopupSeconds { get; set; } = 12;
    public bool FollowWindowsAccent { get; set; } = false;

    public bool AutoPauseOnEarRemove { get; set; } = true;
    public bool AutoResumeOnEarInsert { get; set; } = true;
    public EarPauseMode EarPauseMode { get; set; } = EarPauseMode.OnBothBudsRemoved;
    public bool AllowOffModeInBar { get; set; } = true;

    public bool ConversationWindowsDuckingEnabled { get; set; } = true;
    public int ConversationDuckLevelPercent { get; set; } = 30;

    public bool NotifyOnConnect { get; set; } = true;
    public bool NotifyOnDisconnect { get; set; } = true;
    public bool NotifyOnLowBattery { get; set; } = true;
    public bool NotifyOnOtherDevice { get; set; } = true;
    public int LowBatteryThreshold { get; set; } = 20;

    public string? SelectedDeviceAddress { get; set; }
    public string? LastConnectedDeviceAddress { get; set; }
    public string? LastConnectedDeviceName { get; set; }
    public AirPodsModel? LastConnectedModel { get; set; }
    public AirPodsColor? LastConnectedColor { get; set; }

    public Dictionary<string, DeviceVisualOverride> PerDeviceOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, PairProfileSettings> PerPairSettings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, KnownPairProfile> KnownPairProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ScenarioProfile> ScenarioProfiles { get; set; } = [];
    public List<AutomationRule> AutomationRules { get; set; } = [];
    public int HoldTransparencyDuckPercent { get; set; } = 35;
    public int HoldTransparencyQuickSeconds { get; set; } = 15;
    public HotkeySettings Hotkeys { get; set; } = new();

    // Stage 6 (A11-A26) persisted user preferences
    public List<Services.EqPreset> EqPresets { get; set; } = [];
    public bool BatteryForecastEnabled { get; set; } = true;
    public bool UsageHistoryEnabled { get; set; } = true;
    public bool PauseKeepAliveOnLaptopBattery { get; set; } = true;
    public bool PrivateMiniPlayerMode { get; set; } = false;
    public string? PinnedMediaPlayerId { get; set; }
    public int CaseLowBatteryThreshold { get; set; } = 15;
    public int? TargetChargeAlertPercent { get; set; }
    public string? ObsStatusExportPath { get; set; }

    // Stage 7 (X01-X05) explicit opt-in experimental flag (OFF by default)
    public bool ExperimentalFeaturesEnabled { get; set; } = false;

    public PairProfileSettings GetOrCreatePairSettings(string? bluetoothAddress)
    {
        string key = NormalizePairKey(bluetoothAddress);
        if (PerPairSettings.TryGetValue(key, out var existing))
        {
            existing.ConversationDuckLevelPercent = Math.Clamp(existing.ConversationDuckLevelPercent, 10, 90);
            existing.ConversationDuckRampMs = Math.Clamp(existing.ConversationDuckRampMs, 100, 1000);
            existing.ConversationRestoreRampMs = Math.Clamp(existing.ConversationRestoreRampMs, 150, 2000);
            existing.ConversationQuietRestoreMs = Math.Clamp(existing.ConversationQuietRestoreMs, 500, 10000);
            return existing;
        }

        var created = new PairProfileSettings
        {
            ConversationWindowsDuckingEnabled = ConversationWindowsDuckingEnabled,
            ConversationDuckLevelPercent = Math.Clamp(ConversationDuckLevelPercent, 10, 90),
            EarPauseMode = EarPauseMode
        };
        if (!string.IsNullOrEmpty(key) && key != "default")
            PerPairSettings[key] = created;
        return created;
    }

    public static string NormalizePairKey(string? bluetoothAddress)
    {
        if (string.IsNullOrWhiteSpace(bluetoothAddress))
            return "default";
        return bluetoothAddress.Replace(":", string.Empty, StringComparison.Ordinal)
                               .Replace("-", string.Empty, StringComparison.Ordinal)
                               .Trim()
                               .ToUpperInvariant();
    }
}

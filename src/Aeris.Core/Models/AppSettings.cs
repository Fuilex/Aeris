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
}

public sealed class AppSettings
{
    public string Language { get; set; } = "ru";
    public AppThemePreference Theme { get; set; } = AppThemePreference.System;
    public bool AutoStart { get; set; }
    public bool StartMinimized { get; set; } = false;
    public bool HasCompletedOnboarding { get; set; } = false;

    public bool EnableTransparency { get; set; } = false;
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
    public bool ShowConnectionPopup { get; set; } = true;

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

    public string? LastConnectedDeviceAddress { get; set; }
    public string? LastConnectedDeviceName { get; set; }
    public AirPodsModel? LastConnectedModel { get; set; }
    public AirPodsColor? LastConnectedColor { get; set; }

    public Dictionary<string, DeviceVisualOverride> PerDeviceOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, PairProfileSettings> PerPairSettings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HotkeySettings Hotkeys { get; set; } = new();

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

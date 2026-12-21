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
    /// <summary>Liquid Glass backdrop tone: "auto" (follows theme), "dark", or "light".</summary>
    public string GlassTone { get; set; } = "auto";
    /// <summary>Liquid Glass effect transparency [0.0 = dense .. 1.0 = crystal clear].</summary>
    public double GlassOpacity { get; set; } = 0.65;
    public bool AnimatedBackground { get; set; } = true;
    public string BackgroundStyle { get; set; } = "obsidian";
    public string BackgroundTintHex { get; set; } = string.Empty;
    public string AccentColorHex { get; set; } = "#0A84FF";
    public bool ReduceMotion { get; set; }
    public bool ShowConnectionPopup { get; set; } = true;

    public bool AutoPauseOnEarRemove { get; set; } = true;
    public bool AutoResumeOnEarInsert { get; set; } = true;
    public bool AllowOffModeInBar { get; set; } = true;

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
    public HotkeySettings Hotkeys { get; set; } = new();
}

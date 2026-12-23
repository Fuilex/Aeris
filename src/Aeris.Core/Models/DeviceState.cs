namespace Aeris.Core.Models;

public sealed record BatteryStatus
{
    public int? LeftPercent { get; init; }
    public int? RightPercent { get; init; }
    public int? CasePercent { get; init; }
    public int? SinglePercent { get; init; }

    public bool IsLeftCharging { get; init; }
    public bool IsRightCharging { get; init; }
    public bool IsCaseCharging { get; init; }
    public bool IsSingleCharging { get; init; }

    public int? LastKnownCasePercent { get; init; }
    public DateTimeOffset? LastKnownCaseUpdatedAt { get; init; }

    public DateTimeOffset? LeftUpdatedAt { get; init; }
    public DateTimeOffset? RightUpdatedAt { get; init; }
    public DateTimeOffset? CaseUpdatedAt { get; init; }
    public DateTimeOffset? SingleUpdatedAt { get; init; }

    /// <summary>1 for AACP/HFP exact percent, 10 for BLE Continuity nibble steps.</summary>
    public int PrecisionStep { get; init; } = 10;

    public BatteryDataSource Source { get; init; } = BatteryDataSource.None;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.MinValue;
    public bool IsApproximate => PrecisionStep > 1 || Source == BatteryDataSource.BleContinuity;

    public bool IsStale(DateTimeOffset now, TimeSpan? maxAge = null) =>
        UpdatedAt == DateTimeOffset.MinValue || (now - UpdatedAt) > (maxAge ?? TimeSpan.FromMinutes(10));

    public bool HasAnyReading =>
        LeftPercent.HasValue || RightPercent.HasValue || CasePercent.HasValue || SinglePercent.HasValue;

    public bool HasLiveCaseReading => CasePercent.HasValue;

    public int? EffectiveCasePercent => CasePercent ?? LastKnownCasePercent;

    public int? LowestActivePercent(bool isOverEar)
    {
        if (isOverEar) return SinglePercent;
        int? min = null;
        if (LeftPercent.HasValue && !IsLeftCharging)
            min = min.HasValue ? Math.Min(min.Value, LeftPercent.Value) : LeftPercent.Value;
        if (RightPercent.HasValue && !IsRightCharging)
            min = min.HasValue ? Math.Min(min.Value, RightPercent.Value) : RightPercent.Value;
        return min;
    }

    public static BatteryStatus Empty { get; } = new();
}

public sealed record DeviceCapabilities
{
    public bool SupportsNoiseCancellation { get; init; }
    public bool SupportsTransparency { get; init; }
    public bool SupportsAdaptive { get; init; }
    public bool SupportsOffMode { get; init; }
    public bool RequiresAllowOffSetting { get; init; }
    public bool SupportsConversationAwareness { get; init; }
    public bool SupportsPersonalizedVolume { get; init; }
    public bool SupportsEarDetection { get; init; }
    public bool IsOverEarSingleBattery { get; init; }
    public bool HasChargingCase { get; init; } = true;
    public bool SupportsMicrophoneSelection { get; init; } = true;
    public bool SupportsPressHoldConfig { get; init; }
    public bool SupportsPressSpeed { get; init; }
    public bool SupportsHoldDuration { get; init; }
    public bool SupportsStemModes { get; init; }
    public bool SupportsOneBudAnc { get; init; }
    public bool SupportsToneVolume { get; init; }
    public bool UsesHeadControlButton { get; init; }
    public bool SupportsCustomEq { get; init; }
    public bool SupportsHearingAid { get; init; }
    public bool SupportsMediaAssist { get; init; }
    public bool SupportsHeartRate { get; init; }
    public bool SupportsStereoMic { get; init; }

    public bool SupportsAnyListeningModeControl =>
        SupportsNoiseCancellation || SupportsTransparency || SupportsAdaptive;

    public IReadOnlyList<ListeningMode> GetAvailableModes(bool includeOffMode)
    {
        if (!SupportsAnyListeningModeControl)
            return [];

        var list = new List<ListeningMode>(4);
        if (SupportsOffMode && (!RequiresAllowOffSetting || includeOffMode))
            list.Add(ListeningMode.Off);
        if (SupportsTransparency)
            list.Add(ListeningMode.Transparency);
        if (SupportsAdaptive)
            list.Add(ListeningMode.Adaptive);
        if (SupportsNoiseCancellation)
            list.Add(ListeningMode.NoiseCancellation);
        return list;
    }
}

public sealed record AirPodsDeviceState
{
    public string BluetoothAddress { get; init; } = string.Empty;
    public Guid ContainerId { get; init; }
    public string FriendlyName { get; init; } = "AirPods";
    public ushort? VendorId { get; init; }
    public ushort? ProductId { get; init; }
    /// <summary>Display/visual model (may include manual artwork override).</summary>
    public AirPodsModel ResolvedModel { get; init; } = AirPodsModel.Unknown;
    /// <summary>Hardware-detected model from PID/0x1D/BLE; never altered by manual artwork overrides (W18).</summary>
    public AirPodsModel HardwareModel { get; init; } = AirPodsModel.Unknown;
    public AirPodsColor DetectedColor { get; init; } = AirPodsColor.White;
    public bool IsModelManuallyOverridden { get; init; }

    public bool IsBluetoothEnabled { get; init; } = true;
    public bool IsPaired { get; init; }
    public bool IsConnected { get; init; }
    public bool IsCaseLidOpen { get; init; }

    public BatteryStatus Battery { get; init; } = BatteryStatus.Empty;

    public ListeningMode? ConfirmedListeningMode { get; init; }
    public ListeningMode? PendingListeningMode { get; init; }
    public ListeningMode? EffectiveListeningMode => PendingListeningMode ?? ConfirmedListeningMode;

    public EarDetectionState EarStateLeft { get; init; } = EarDetectionState.Unknown;
    public EarDetectionState EarStateRight { get; init; } = EarDetectionState.Unknown;

    public bool? ConversationAwarenessEnabled { get; init; }
    public bool? PersonalizedVolumeEnabled { get; init; }
    public bool? OneBudAncEnabled { get; init; }
    public int? AdaptiveNoiseStrength { get; init; }
    public int? ChimeVolume { get; init; }
    public bool? AllowOffListeningMode { get; init; }
    public bool? EarDetectionHardwareEnabled { get; init; }
    public MicrophoneMode? MicrophoneMode { get; init; }
    public PressSpeed? PressSpeed { get; init; }
    public HoldDuration? HoldDuration { get; init; }
    public StemModes? StemModes { get; init; }
    public PressHoldAction PressHoldLeft { get; init; } = PressHoldAction.NoiseControl;
    public PressHoldAction PressHoldRight { get; init; } = PressHoldAction.NoiseControl;

    public HardwareSettingState<bool> ConversationAwarenessSync { get; init; } = HardwareSettingState<bool>.UnknownState;
    public HardwareSettingState<bool> PersonalizedVolumeSync { get; init; } = HardwareSettingState<bool>.UnknownState;
    public HardwareSettingState<bool> OneBudAncSync { get; init; } = HardwareSettingState<bool>.UnknownState;
    public HardwareSettingState<bool> AllowOffSync { get; init; } = HardwareSettingState<bool>.UnknownState;
    public HardwareSettingState<int> AdaptiveNoiseStrengthSync { get; init; } = HardwareSettingState<int>.UnknownState;
    public HardwareSettingState<int> ChimeVolumeSync { get; init; } = HardwareSettingState<int>.UnknownState;
    public HardwareSettingState<MicrophoneMode> MicrophoneModeSync { get; init; } = HardwareSettingState<MicrophoneMode>.UnknownState;
    public HardwareSettingState<PressSpeed> PressSpeedSync { get; init; } = HardwareSettingState<PressSpeed>.UnknownState;
    public HardwareSettingState<HoldDuration> HoldDurationSync { get; init; } = HardwareSettingState<HoldDuration>.UnknownState;
    public HardwareSettingState<StemModes> StemModesSync { get; init; } = HardwareSettingState<StemModes>.UnknownState;

    public bool? EffectiveConversationAwareness => ConversationAwarenessSync.EffectiveValue ?? ConversationAwarenessEnabled;
    public bool? EffectivePersonalizedVolume => PersonalizedVolumeSync.EffectiveValue ?? PersonalizedVolumeEnabled;
    public bool? EffectiveOneBudAnc => OneBudAncSync.EffectiveValue ?? OneBudAncEnabled;
    public bool? EffectiveAllowOff => AllowOffSync.EffectiveValue ?? AllowOffListeningMode;
    public int? EffectiveAdaptiveNoiseStrength => AdaptiveNoiseStrengthSync.EffectiveValue ?? AdaptiveNoiseStrength;
    public int? EffectiveChimeVolume => ChimeVolumeSync.EffectiveValue ?? ChimeVolume;
    public MicrophoneMode? EffectiveMicrophoneMode => MicrophoneModeSync.EffectiveValue ?? MicrophoneMode;
    public PressSpeed? EffectivePressSpeed => PressSpeedSync.EffectiveValue ?? PressSpeed;
    public HoldDuration? EffectiveHoldDuration => HoldDurationSync.EffectiveValue ?? HoldDuration;
    public StemModes? EffectiveStemModes => StemModesSync.EffectiveValue ?? StemModes;

    public IReadOnlyList<KnownPairSummary> KnownPairs { get; init; } = [];
    public bool IsCaseLidStateInferred { get; init; }

    public byte? LastConversationLevel { get; init; }
    public ConversationDuckDiagnostics ConversationDiagnostics { get; init; } = ConversationDuckDiagnostics.Empty;

    public CustomEqSettings CustomEq { get; init; } = CustomEqSettings.Default;
    public bool HasReceivedHardwareCustomEq { get; init; }

    // W19: Existing Hearing Aid (0x2C/0x33) & Media Assist (0x53) flags — never automated, never edits audiograms.
    public bool? HearingAidEnrolled { get; init; }
    public bool? HearingAidEnabled { get; init; }
    public bool? HearingAssistEnabled { get; init; }
    public bool? MediaAssistEnrolled { get; init; }
    public bool? MediaAssistCallsEnabled { get; init; }
    public bool? MediaAssistMediaEnabled { get; init; }
    public bool HasMediaAssistRecord { get; init; }

    // W20: Volatile, opt-in AirPods Pro 3 Heart Rate session (never persisted, never logged, never exported).
    public bool HeartRateSessionActive { get; init; }
    public byte? HeartRateBpm { get; init; }
    public byte? HeartRateConfidence { get; init; }
    public DateTimeOffset? HeartRateUpdatedAtUtc { get; init; }

    public string? FirmwareVersion { get; init; }
    public string? SerialNumber { get; init; }
    public string? AppleModelNumber { get; init; }
    public bool PrimaryBudIsLeft { get; init; } = true;
    public bool PrimaryBudConfirmedByRolePacket { get; init; }

    public DriverIntegrationStatus DriverStatus { get; init; } = DriverIntegrationStatus.NotInstalled;
    public AerisServiceStatus ServiceStatus { get; init; } = AerisServiceStatus.NotInstalled;
    public string ServiceDetail { get; init; } = string.Empty;
    public bool IsAdvancedControlAvailable => DriverStatus == DriverIntegrationStatus.Connected;

    public bool IsDemoData { get; init; }
}

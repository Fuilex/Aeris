using Aeris.Core.Models;

namespace Aeris.Core.Models;

/// <summary>
/// Scenario profile with nullable/inheritable fields (A04).
/// ApplyCustomEq and ApplyVolume are opt-in so profiles never surprise the user.
/// </summary>
public sealed class ScenarioProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public bool IsBuiltInDraft { get; set; }
    public bool IsEnabled { get; set; }

    public ListeningMode? ListeningMode { get; set; }
    public int? AdaptiveNoiseStrength { get; set; }
    public ConversationActionMode? ConversationActionMode { get; set; }
    public int? ConversationDuckLevelPercent { get; set; }
    public EarPauseMode? EarPauseMode { get; set; }
    public MicrophoneMode? MicrophoneMode { get; set; }
    public bool? SuppressPopups { get; set; }
    public bool? LowAudioLatency { get; set; }

    public bool ApplyVolume { get; set; }
    public float? TargetVolume01 { get; set; }
    public bool ApplyCustomEq { get; set; }
    public CustomEqSettings? TargetCustomEq { get; set; }

    public Dictionary<string, float> AppVolumeOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public ScenarioProfile CloneWithName(string newName) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Name = newName,
        IsBuiltInDraft = false,
        IsEnabled = IsEnabled,
        ListeningMode = ListeningMode,
        AdaptiveNoiseStrength = AdaptiveNoiseStrength,
        ConversationActionMode = ConversationActionMode,
        ConversationDuckLevelPercent = ConversationDuckLevelPercent,
        EarPauseMode = EarPauseMode,
        MicrophoneMode = MicrophoneMode,
        SuppressPopups = SuppressPopups,
        LowAudioLatency = LowAudioLatency,
        ApplyVolume = ApplyVolume,
        TargetVolume01 = TargetVolume01,
        ApplyCustomEq = ApplyCustomEq,
        TargetCustomEq = TargetCustomEq,
        AppVolumeOverrides = new Dictionary<string, float>(AppVolumeOverrides, StringComparer.OrdinalIgnoreCase)
    };
}

public enum AutomationTriggerKind
{
    Connected = 0,
    EarState = 1,
    BatteryBelow = 2,
    TimeWindow = 3,
    AppAudioActive = 4,
    CallActive = 5,
    Hotkey = 6
}

/// <summary>
/// Strictly local, scriptless "When / If / Then / After" rule (A05).
/// Never allows arbitrary shell or command execution.
/// </summary>
public sealed class AutomationRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public bool IsEnabled { get; set; }
    public int Priority { get; set; } = 40;

    public AutomationTriggerKind Trigger { get; set; }
    public string? TriggerAppId { get; set; }
    public int? BatteryThresholdPercent { get; set; }
    public int? TimeStartHour { get; set; }
    public int? TimeEndHour { get; set; }
    public EarDetectionState? RequiredEarState { get; set; }
    public string? RequiredPairAddress { get; set; }
    public List<string> ExcludedApps { get; set; } = [];

    public int EnterDelaySeconds { get; set; } = 0;
    public int ExitDelaySeconds { get; set; } = 0;
    public int CooldownSeconds { get; set; } = 0;

    public string? TargetProfileId { get; set; }
    public ListeningMode? SetListeningMode { get; set; }
    public ConversationActionMode? SetConversationAction { get; set; }
    public bool RestoreOnExit { get; set; } = true;
}

public static class DefaultScenarioDrafts
{
    public static List<ScenarioProfile> CreateDrafts(bool isEn) =>
    [
        new ScenarioProfile
        {
            Id = "draft-music",
            Name = isEn ? "Music" : "Музыка",
            IsBuiltInDraft = true,
            IsEnabled = false,
            ListeningMode = ListeningMode.NoiseCancellation,
            ConversationActionMode = ConversationActionMode.DuckMusicOnly,
            ConversationDuckLevelPercent = 25
        },
        new ScenarioProfile
        {
            Id = "draft-game",
            Name = isEn ? "Gaming" : "Игра",
            IsBuiltInDraft = true,
            IsEnabled = false,
            LowAudioLatency = true,
            SuppressPopups = true,
            ConversationActionMode = ConversationActionMode.DuckSelectedApps
        },
        new ScenarioProfile
        {
            Id = "draft-call",
            Name = isEn ? "Call" : "Звонок",
            IsBuiltInDraft = true,
            IsEnabled = false,
            ListeningMode = ListeningMode.Transparency,
            ConversationActionMode = ConversationActionMode.HardwareOnly
        },
        new ScenarioProfile
        {
            Id = "draft-movie",
            Name = isEn ? "Movie" : "Кино",
            IsBuiltInDraft = true,
            IsEnabled = false,
            EarPauseMode = EarPauseMode.OnOneBudRemoved,
            SuppressPopups = true
        },
        new ScenarioProfile
        {
            Id = "draft-night",
            Name = isEn ? "Night" : "Ночь",
            IsBuiltInDraft = true,
            IsEnabled = false,
            SuppressPopups = true,
            ApplyVolume = false,
            TargetVolume01 = 0.45f
        },
        new ScenarioProfile
        {
            Id = "draft-work",
            Name = isEn ? "Work" : "Работа",
            IsBuiltInDraft = true,
            IsEnabled = false,
            ListeningMode = ListeningMode.Adaptive,
            ConversationActionMode = ConversationActionMode.DuckMusicOnly
        }
    ];
}

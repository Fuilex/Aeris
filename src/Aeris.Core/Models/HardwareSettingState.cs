using Aeris.Core.Models;

namespace Aeris.Core.Models;

/// <summary>
/// Tracks hardware command sync state separately from confirmed device reports so
/// intermediate battery updates never snap pending toggles back and unknown settings
/// are never fabricated as false.
/// </summary>
public sealed record HardwareSettingState<T>(
    T? ConfirmedValue = default,
    T? RequestedValue = default,
    SettingSyncStatus Status = SettingSyncStatus.Unknown,
    DateTimeOffset? LastSentAtUtc = null,
    DateTimeOffset? LastConfirmedAtUtc = null,
    string? LastError = null,
    long Sequence = 0) where T : struct
{
    public static HardwareSettingState<T> UnknownState { get; } = new();

    public T? EffectiveValue => Status switch
    {
        SettingSyncStatus.Pending or SettingSyncStatus.SentUnconfirmed => RequestedValue ?? ConfirmedValue,
        _ => ConfirmedValue
    };

    public HardwareSettingState<T> WithPending(T requested, DateTimeOffset sentAtUtc, long sequence) => this with
    {
        RequestedValue = requested,
        Status = SettingSyncStatus.Pending,
        LastSentAtUtc = sentAtUtc,
        LastError = null,
        Sequence = sequence
    };

    public HardwareSettingState<T> WithSentUnconfirmed(long expectedSequence) =>
        Status == SettingSyncStatus.Pending && Sequence == expectedSequence
            ? this with { Status = SettingSyncStatus.SentUnconfirmed }
            : this;

    public HardwareSettingState<T> WithFailed(long expectedSequence, string? error) =>
        Sequence == expectedSequence
            ? this with
            {
                RequestedValue = null,
                Status = SettingSyncStatus.Failed,
                LastError = error
            }
            : this;

    public HardwareSettingState<T> WithConfirmed(T confirmed, DateTimeOffset confirmedAtUtc) => this with
    {
        ConfirmedValue = confirmed,
        RequestedValue = null,
        Status = SettingSyncStatus.Confirmed,
        LastConfirmedAtUtc = confirmedAtUtc,
        LastError = null
    };
}

/// <summary>
/// Sanitized diagnostic snapshot of the Conversation Awareness (0x28 + 0x4B) pipeline.
/// Never stores raw audio, serial numbers, MAC addresses, or Bluetooth keys.
/// </summary>
public sealed record ConversationDuckDiagnostics
{
    public static ConversationDuckDiagnostics Empty { get; } = new();

    public DateTimeOffset? Last0x28SentAtUtc { get; init; }
    public bool? Last0x28WriteSucceeded { get; init; }
    public bool? Last0x28ReportedValue { get; init; }
    public DateTimeOffset? Last0x28ReportedAtUtc { get; init; }

    public long Level0x4BCount { get; init; }
    public byte? Last0x4BLevel { get; init; }
    public DateTimeOffset? Last0x4BAtUtc { get; init; }

    public string? BoundEndpointName { get; init; }
    public bool IsEndpointBound { get; init; }

    public ConversationEpisodeState EpisodeState { get; init; } = ConversationEpisodeState.Idle;
    public float? PreDuckVolume { get; init; }
    public float? CurrentTargetVolume { get; init; }
    public float? LastAppliedVolume { get; init; }

    public string? LastSkipReason { get; init; }
    public string? LastVolumeApplyResult { get; init; }
}

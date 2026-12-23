namespace Aeris.Core.Services;

public enum SleepTimerPhase
{
    Idle = 0,
    Countdown = 1,
    FadingOut = 2,
    Completed = 3
}

public sealed record SleepTimerTickResult(
    SleepTimerPhase Phase,
    TimeSpan Remaining,
    float? FadeMultiplier01,
    bool ShouldPauseMediaNow,
    bool ShouldRestoreBaselineNow);

/// <summary>
/// Deterministic Sleep Timer engine (A17): supports 15/30/45/60 min, custom duration, and End-of-Track mode.
/// Smoothly fades out media during the final fade window, pauses playback, and signals baseline volume restoration
/// without disturbing calls or unrelated outputs.
/// </summary>
public sealed class SleepTimerEngine
{
    private DateTimeOffset? _endAtUtc;
    private TimeSpan _fadeDuration = TimeSpan.FromSeconds(10);
    private bool _endOfTrackMode;
    private string? _initialTrackKey;
    private bool _userModifiedVolumeDuringFade;

    public SleepTimerPhase Phase { get; private set; } = SleepTimerPhase.Idle;
    public bool IsActive => Phase is SleepTimerPhase.Countdown or SleepTimerPhase.FadingOut;
    public bool IsEndOfTrackMode => _endOfTrackMode;
    public DateTimeOffset? EndAtUtc => _endAtUtc;

    public void StartMinutes(int minutes, DateTimeOffset nowUtc, int fadeSeconds = 10)
    {
        int clamped = Math.Clamp(minutes, 1, 480);
        _endOfTrackMode = false;
        _initialTrackKey = null;
        _fadeDuration = TimeSpan.FromSeconds(Math.Clamp(fadeSeconds, 2, 30));
        _endAtUtc = nowUtc.AddMinutes(clamped);
        _userModifiedVolumeDuringFade = false;
        Phase = SleepTimerPhase.Countdown;
    }

    public void StartEndOfTrack(string currentTrackKey)
    {
        _endOfTrackMode = true;
        _initialTrackKey = currentTrackKey ?? string.Empty;
        _endAtUtc = null;
        _userModifiedVolumeDuringFade = false;
        Phase = SleepTimerPhase.Countdown;
    }

    public void Extend(int extraMinutes, DateTimeOffset nowUtc)
    {
        if (!IsActive || _endOfTrackMode) return;
        _endAtUtc = (_endAtUtc ?? nowUtc).AddMinutes(Math.Clamp(extraMinutes, 1, 180));
        Phase = SleepTimerPhase.Countdown;
    }

    public void NotifyManualVolumeChangeDuringFade()
    {
        if (Phase == SleepTimerPhase.FadingOut)
            _userModifiedVolumeDuringFade = true;
    }

    public bool Cancel()
    {
        bool wasFading = Phase == SleepTimerPhase.FadingOut;
        Phase = SleepTimerPhase.Idle;
        _endAtUtc = null;
        _endOfTrackMode = false;
        _initialTrackKey = null;
        return wasFading && !_userModifiedVolumeDuringFade;
    }

    public SleepTimerTickResult Tick(
        DateTimeOffset nowUtc,
        bool isCallActive,
        bool isAirPodsOutputActive,
        string? currentTrackKey = null)
    {
        if (!IsActive)
            return new SleepTimerTickResult(Phase, TimeSpan.Zero, null, false, false);

        // Never disturb an active call or unrelated desktop speaker output
        if (isCallActive || !isAirPodsOutputActive)
            return new SleepTimerTickResult(Phase, _endAtUtc.HasValue ? MaxZero(_endAtUtc.Value - nowUtc) : TimeSpan.Zero, null, false, false);

        if (_endOfTrackMode)
        {
            if (!string.IsNullOrEmpty(_initialTrackKey) &&
                !string.IsNullOrEmpty(currentTrackKey) &&
                !string.Equals(_initialTrackKey, currentTrackKey, StringComparison.Ordinal))
            {
                Phase = SleepTimerPhase.Completed;
                return new SleepTimerTickResult(Phase, TimeSpan.Zero, null, ShouldPauseMediaNow: true, ShouldRestoreBaselineNow: false);
            }
            return new SleepTimerTickResult(Phase, TimeSpan.Zero, null, false, false);
        }

        var remaining = _endAtUtc!.Value - nowUtc;
        if (remaining <= TimeSpan.Zero)
        {
            Phase = SleepTimerPhase.Completed;
            return new SleepTimerTickResult(
                Phase,
                TimeSpan.Zero,
                FadeMultiplier01: 0.05f,
                ShouldPauseMediaNow: true,
                ShouldRestoreBaselineNow: !_userModifiedVolumeDuringFade);
        }

        if (remaining <= _fadeDuration)
        {
            Phase = SleepTimerPhase.FadingOut;
            float ratio = (float)Math.Clamp(remaining.TotalSeconds / _fadeDuration.TotalSeconds, 0.05, 1.0);
            // Smooth ease-out curve
            float mult = ratio * ratio;
            return new SleepTimerTickResult(Phase, remaining, _userModifiedVolumeDuringFade ? null : mult, false, false);
        }

        Phase = SleepTimerPhase.Countdown;
        return new SleepTimerTickResult(Phase, remaining, null, false, false);
    }

    private static TimeSpan MaxZero(TimeSpan ts) => ts < TimeSpan.Zero ? TimeSpan.Zero : ts;
}

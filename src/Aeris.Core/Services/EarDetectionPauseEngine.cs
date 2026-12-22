using Aeris.Core.Models;

namespace Aeris.Core.Services;

public enum EarPauseActionKind
{
    None = 0,
    Pause = 1,
    Resume = 2
}

public sealed record EarPauseDecision(
    EarPauseActionKind Action,
    string Reason,
    string? TargetSessionId = null);

public sealed record EarPauseOptions
{
    public bool AutoPauseEnabled { get; init; } = true;
    public bool AutoResumeEnabled { get; init; } = true;
    public EarPauseMode Mode { get; init; } = EarPauseMode.OnBothBudsRemoved;
    public PreferredBudSide PreferredBud { get; init; } = PreferredBudSide.Either;
    public int DebounceMs { get; init; } = 600;
    public int ResumeWindowSeconds { get; init; } = 15;
}

/// <summary>
/// Pure, clock-injected smart auto-pause / auto-resume state machine for AirPods ear detection.
/// Distinguishes Unknown from OutOfEar/InCase, supports Both / One / Selected bud removal modes,
/// tracks the specific session ID paused by Aeris, and respects manual pauses and resume windows.
/// </summary>
public sealed class EarDetectionPauseEngine
{
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _gate = new();

    private EarPauseOptions _options = new();
    private bool _hasBaseline;
    private bool _lastWornForPlayback;
    private int _lastInEarCount;
    private EarDetectionState _lastLeft = EarDetectionState.Unknown;
    private EarDetectionState _lastRight = EarDetectionState.Unknown;

    private string? _pausedSessionId;
    private DateTimeOffset? _pausedAtUtc;

    private EarPauseActionKind _pendingAction = EarPauseActionKind.None;
    private DateTimeOffset? _pendingExecuteAtUtc;
    private string _pendingReason = string.Empty;

    public EarDetectionPauseEngine(Func<DateTimeOffset>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public string? PausedSessionId
    {
        get { lock (_gate) return _pausedSessionId; }
    }

    public bool HasPendingAction
    {
        get { lock (_gate) return _pendingAction != EarPauseActionKind.None; }
    }

    public void UpdateOptions(EarPauseOptions options)
    {
        lock (_gate)
        {
            bool resumeDisabled = _options.AutoResumeEnabled && !options.AutoResumeEnabled;
            bool pauseDisabled = _options.AutoPauseEnabled && !options.AutoPauseEnabled;
            _options = options with
            {
                DebounceMs = Math.Clamp(options.DebounceMs, 0, 5000),
                ResumeWindowSeconds = Math.Clamp(options.ResumeWindowSeconds, 3, 600)
            };

            if (resumeDisabled || pauseDisabled)
            {
                _pausedSessionId = null;
                _pausedAtUtc = null;
                ClearPendingLocked();
            }
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _hasBaseline = false;
            _lastWornForPlayback = false;
            _lastInEarCount = 0;
            _lastLeft = EarDetectionState.Unknown;
            _lastRight = EarDetectionState.Unknown;
            _pausedSessionId = null;
            _pausedAtUtc = null;
            ClearPendingLocked();
        }
    }

    /// <summary>
    /// Informs the engine that Aeris actually paused a specific GSMTC session.
    /// </summary>
    public void RecordSessionPausedByAeris(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;
        lock (_gate)
        {
            _pausedSessionId = sessionId;
            _pausedAtUtc = _utcNow();
        }
    }

    /// <summary>
    /// Call when user manually pauses/stops or starts playback on another player so Aeris never overrides user intent.
    /// </summary>
    public void NotifyExternalPlaybackChanged(string? sessionId, bool isPlaying)
    {
        lock (_gate)
        {
            if (_pausedSessionId is null) return;
            // If user started playing any session (same or different) or manually interacted, forget our paused marker
            if (isPlaying || (!string.IsNullOrWhiteSpace(sessionId) && !string.Equals(sessionId, _pausedSessionId, StringComparison.OrdinalIgnoreCase)))
            {
                _pausedSessionId = null;
                _pausedAtUtc = null;
            }
        }
    }

    /// <summary>
    /// Processes a new ear detection sample. Never triggers on Unknown or the initial baseline sample.
    /// </summary>
    public void UpdateEarState(EarDetectionState left, EarDetectionState right, bool isOverEar)
    {
        lock (_gate)
        {
            // Never treat Unknown as a physical removal!
            if (left == EarDetectionState.Unknown && right == EarDetectionState.Unknown)
                return;

            // Merge known partial states without treating an Unknown side as removed
            EarDetectionState effLeft = left == EarDetectionState.Unknown ? _lastLeft : left;
            EarDetectionState effRight = right == EarDetectionState.Unknown ? _lastRight : right;

            int inEarCount = isOverEar
                ? ((effLeft == EarDetectionState.InEar || effRight == EarDetectionState.InEar) ? 1 : 0)
                : (effLeft == EarDetectionState.InEar ? 1 : 0) + (effRight == EarDetectionState.InEar ? 1 : 0);

            bool wornForPlayback = EvaluateWornState(effLeft, effRight, isOverEar, inEarCount);

            if (!_hasBaseline)
            {
                _hasBaseline = true;
                _lastLeft = effLeft;
                _lastRight = effRight;
                _lastInEarCount = inEarCount;
                _lastWornForPlayback = wornForPlayback;
                return;
            }

            bool prevWorn = _lastWornForPlayback;
            int prevCount = _lastInEarCount;
            _lastLeft = effLeft;
            _lastRight = effRight;
            _lastInEarCount = inEarCount;
            _lastWornForPlayback = wornForPlayback;

            // Special handling for OnOneBudRemoved when starting with 2 buds -> removing 1 (2 -> 1) OR starting with 1 bud -> removing it (1 -> 0):
            bool shouldTriggerPause;
            bool shouldTriggerResume;

            if (!isOverEar && _options.Mode == EarPauseMode.OnOneBudRemoved)
            {
                shouldTriggerPause = inEarCount < prevCount;
                shouldTriggerResume = inEarCount > prevCount && _pausedSessionId is not null;
            }
            else
            {
                shouldTriggerPause = prevWorn && !wornForPlayback;
                shouldTriggerResume = !prevWorn && wornForPlayback;
            }

            if (shouldTriggerPause)
            {
                if (_options.AutoPauseEnabled)
                {
                    ScheduleLocked(EarPauseActionKind.Pause, $"ear-removed:{prevCount}->{inEarCount}");
                }
                else
                {
                    ClearPendingLocked();
                }
            }
            else if (shouldTriggerResume)
            {
                // If user put the bud back within the debounce window, cancel the pending pause cleanly!
                if (_pendingAction == EarPauseActionKind.Pause)
                {
                    ClearPendingLocked();
                }
                else if (_options.AutoResumeEnabled && _pausedSessionId is not null)
                {
                    ScheduleLocked(EarPauseActionKind.Resume, $"ear-inserted:{prevCount}->{inEarCount}");
                }
            }
        }
    }

    public EarPauseDecision EvaluatePending()
    {
        lock (_gate)
        {
            if (_pendingAction == EarPauseActionKind.None || !_pendingExecuteAtUtc.HasValue)
                return new EarPauseDecision(EarPauseActionKind.None, "no-pending");

            DateTimeOffset now = _utcNow();
            if (now < _pendingExecuteAtUtc.Value)
                return new EarPauseDecision(EarPauseActionKind.None, "waiting-debounce");

            EarPauseActionKind action = _pendingAction;
            string reason = _pendingReason;
            ClearPendingLocked();

            if (action == EarPauseActionKind.Pause)
            {
                return _options.AutoPauseEnabled
                    ? new EarPauseDecision(EarPauseActionKind.Pause, reason)
                    : new EarPauseDecision(EarPauseActionKind.None, "auto-pause-disabled");
            }

            if (action == EarPauseActionKind.Resume)
            {
                if (!_options.AutoResumeEnabled || _pausedSessionId is null || !_pausedAtUtc.HasValue)
                    return new EarPauseDecision(EarPauseActionKind.None, "no-paused-session");

                string sessionId = _pausedSessionId;
                DateTimeOffset pausedAt = _pausedAtUtc.Value;
                _pausedSessionId = null;
                _pausedAtUtc = null;

                if ((now - pausedAt).TotalSeconds > _options.ResumeWindowSeconds)
                    return new EarPauseDecision(EarPauseActionKind.None, "resume-window-expired");

                return new EarPauseDecision(EarPauseActionKind.Resume, reason, sessionId);
            }

            return new EarPauseDecision(EarPauseActionKind.None, "idle");
        }
    }

    private bool EvaluateWornState(EarDetectionState left, EarDetectionState right, bool isOverEar, int inEarCount)
    {
        if (isOverEar)
            return inEarCount > 0;

        return _options.Mode switch
        {
            EarPauseMode.OnBothBudsRemoved => inEarCount > 0,
            EarPauseMode.OnOneBudRemoved => left == EarDetectionState.InEar && right == EarDetectionState.InEar,
            EarPauseMode.OnSelectedBudRemoved => _options.PreferredBud switch
            {
                PreferredBudSide.Left => left == EarDetectionState.InEar,
                PreferredBudSide.Right => right == EarDetectionState.InEar,
                _ => inEarCount > 0
            },
            _ => inEarCount > 0
        };
    }

    private void ScheduleLocked(EarPauseActionKind kind, string reason)
    {
        _pendingAction = kind;
        _pendingReason = reason;
        _pendingExecuteAtUtc = _utcNow().AddMilliseconds(_options.DebounceMs);
    }

    private void ClearPendingLocked()
    {
        _pendingAction = EarPauseActionKind.None;
        _pendingReason = string.Empty;
        _pendingExecuteAtUtc = null;
    }
}

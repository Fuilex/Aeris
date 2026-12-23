using Aeris.Core.Models;

namespace Aeris.Core.Services;

public interface IConversationVolumeBackend
{
    bool TryGetEndpointVolume(string endpointId, out float level, out bool isMuted);
    bool TrySetEndpointVolume(string endpointId, float level01, out string result);
    bool IsCallActive();
}

public sealed record ConversationDuckerOptions
{
    public bool WindowsDuckingEnabled { get; init; } = true;
    public int DuckPercent { get; init; } = 30;
    public int DuckRampMs { get; init; } = 200;
    public int RestoreRampMs { get; init; } = 450;
    public int QuietRestoreMs { get; init; } = 2000;
    public float SameVolumeTolerance { get; init; } = 0.008f;
    public int LongSpeechPauseSeconds { get; init; } = 0;
}

/// <summary>
/// Deterministic, clock-injected Conversation Awareness ducking state machine.
/// Derived in concept from WPods ConversationDucker (GPL-3.0) with Aeris smooth ramping,
/// EventContext-aware manual override tracking, connection-generation isolation, and call guards.
/// </summary>
public sealed class ConversationDuckerEngine
{
    // Recovery curve indexed by 0x4B level 0..7 (matches WPods ConversationDucker.Recovery).
    // Levels 1-2 hold the ducked floor; 3..7 step linearly back toward pre-duck volume in 1/6 increments.
    private static readonly float[] RecoveryCurve = [0f, 0f, 0f, 1f / 6f, 2f / 6f, 3f / 6f, 4f / 6f, 5f / 6f];
    private const int LowestLevel = 2;
    private const int LastStepLevel = 7;

    private readonly IConversationVolumeBackend _backend;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _gate = new();

    private ConversationDuckerOptions _options = new();
    private bool? _hardwareFeatureEnabled;
    private string? _boundEndpointId;
    private string? _boundEndpointName;
    private long _boundGeneration;

    // Active episode state
    private ConversationEpisodeState _episodeState = ConversationEpisodeState.Idle;
    private string? _episodeEndpointId;
    private long _episodeGeneration;
    private float _startVolume;
    private float _lastWrittenVolume = float.NaN;
    private int _currentLevel;
    private DateTimeOffset? _speechStartedAtUtc;
    private bool _longSpeechPauseFired;

    // Smooth ramp state
    private bool _rampActive;
    private float _rampFrom;
    private float _rampTo;
    private DateTimeOffset _rampStartUtc;
    private TimeSpan _rampDuration;
    private bool _endEpisodeAfterRamp;

    // Quiet timeout (armed ONLY on levels 3..7, cancelled on 1..2 / 8..9 / end)
    private DateTimeOffset? _quietDeadlineUtc;
    // Safety reset when user manually overrode volume and AirPods never emit a closing 8/9
    private DateTimeOffset? _overrideResetDeadlineUtc;

    // Diagnostics
    private ConversationDuckDiagnostics _diagnostics = ConversationDuckDiagnostics.Empty;

    public event EventHandler<ConversationDuckDiagnostics>? DiagnosticsChanged;
    public event EventHandler? LongSpeechPauseRequested;

    public ConversationDuckerEngine(IConversationVolumeBackend backend, Func<DateTimeOffset>? utcNow = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public ConversationDuckDiagnostics Diagnostics
    {
        get { lock (_gate) return _diagnostics; }
    }

    public ConversationEpisodeState State
    {
        get { lock (_gate) return _episodeState; }
    }

    public bool HasPendingTimerOrRamp
    {
        get
        {
            lock (_gate)
            {
                return _rampActive
                    || _quietDeadlineUtc.HasValue
                    || _overrideResetDeadlineUtc.HasValue
                    || (_episodeState is ConversationEpisodeState.Ducking or ConversationEpisodeState.Ducked
                        && _options.LongSpeechPauseSeconds > 0
                        && !_longSpeechPauseFired);
            }
        }
    }

    public void UpdateOptions(ConversationDuckerOptions options)
    {
        ConversationDuckDiagnostics? notify = null;
        lock (_gate)
        {
            int prevPercent = _options.DuckPercent;
            bool wasEnabled = _options.WindowsDuckingEnabled;
            _options = options with
            {
                DuckPercent = Math.Clamp(options.DuckPercent, 10, 90),
                DuckRampMs = Math.Clamp(options.DuckRampMs, 100, 1000),
                RestoreRampMs = Math.Clamp(options.RestoreRampMs, 150, 2000),
                QuietRestoreMs = Math.Clamp(options.QuietRestoreMs, 500, 10000),
                SameVolumeTolerance = Math.Clamp(options.SameVolumeTolerance, 0.002f, 0.05f),
                LongSpeechPauseSeconds = Math.Max(0, options.LongSpeechPauseSeconds)
            };

            if (wasEnabled && !_options.WindowsDuckingEnabled && IsActiveEpisodeLocked())
            {
                RestoreImmediatelyAndEndLocked("windows-ducking-disabled");
                notify = _diagnostics;
            }
            else if (_options.WindowsDuckingEnabled && _options.DuckPercent != prevPercent && IsActiveEpisodeLocked())
            {
                ReapplyCurrentLevelLocked("duck-percent-changed");
                notify = _diagnostics;
            }
        }

        if (notify is not null)
            DiagnosticsChanged?.Invoke(this, notify);
    }

    public void Record0x28Sent(bool writeSucceeded)
    {
        ConversationDuckDiagnostics snap;
        lock (_gate)
        {
            _diagnostics = _diagnostics with
            {
                Last0x28SentAtUtc = _utcNow(),
                Last0x28WriteSucceeded = writeSucceeded
            };
            snap = _diagnostics;
        }
        DiagnosticsChanged?.Invoke(this, snap);
    }

    public void OnHardwareConversationAwarenessReported(bool enabled)
    {
        ConversationDuckDiagnostics snap;
        lock (_gate)
        {
            _hardwareFeatureEnabled = enabled;
            _diagnostics = _diagnostics with
            {
                Last0x28ReportedValue = enabled,
                Last0x28ReportedAtUtc = _utcNow()
            };

            if (!enabled && IsActiveEpisodeLocked())
            {
                RestoreImmediatelyAndEndLocked("hardware-feature-disabled");
            }
            snap = _diagnostics;
        }
        DiagnosticsChanged?.Invoke(this, snap);
    }

    /// <summary>
    /// Updates the bound AirPods render endpoint and connection generation.
    /// If an episode was active on a DIFFERENT previous endpoint, restores the previous endpoint
    /// (only if still owned by Aeris) and NEVER applies that volume to the new endpoint.
    /// </summary>
    public void BindEndpoint(string? endpointId, string? endpointName, long connectionGeneration, string reason = "rebind")
    {
        ConversationDuckDiagnostics snap;
        lock (_gate)
        {
            bool changed = !string.Equals(_boundEndpointId, endpointId, StringComparison.OrdinalIgnoreCase)
                || _boundGeneration != connectionGeneration;

            if (changed && _episodeState != ConversationEpisodeState.Idle)
            {
                if (IsActiveEpisodeLocked())
                {
                    RestoreImmediatelyAndEndLocked($"endpoint-changed:{reason}");
                }
                else
                {
                    EndEpisodeLocked($"endpoint-changed:{reason}");
                }
            }

            _boundEndpointId = string.IsNullOrWhiteSpace(endpointId) ? null : endpointId;
            _boundEndpointName = string.IsNullOrWhiteSpace(endpointName) ? null : endpointName;
            _boundGeneration = connectionGeneration;

            _diagnostics = _diagnostics with
            {
                BoundEndpointName = _boundEndpointName,
                IsEndpointBound = _boundEndpointId is not null
            };
            snap = _diagnostics;
        }
        DiagnosticsChanged?.Invoke(this, snap);
    }

    public void OnCallStateChanged(bool callActive)
    {
        ConversationDuckDiagnostics? notify = null;
        lock (_gate)
        {
            if (callActive && IsActiveEpisodeLocked())
            {
                RestoreImmediatelyAndEndLocked("call-started");
                notify = _diagnostics;
            }
        }
        if (notify is not null)
            DiagnosticsChanged?.Invoke(this, notify);
    }

    public void OnSuspendOrShutdown(string reason)
    {
        ConversationDuckDiagnostics? notify = null;
        lock (_gate)
        {
            if (IsActiveEpisodeLocked())
            {
                RestoreImmediatelyAndEndLocked(reason);
                notify = _diagnostics;
            }
            else if (_episodeState != ConversationEpisodeState.Idle)
            {
                EndEpisodeLocked(reason);
                notify = _diagnostics;
            }
        }
        if (notify is not null)
            DiagnosticsChanged?.Invoke(this, notify);
    }

    public void OnConversationLevel(byte level, string? endpointId, long connectionGeneration)
    {
        if (level is < 1 or > 9)
            return;

        ConversationDuckDiagnostics snap;
        lock (_gate)
        {
            DateTimeOffset now = _utcNow();
            _diagnostics = _diagnostics with
            {
                Level0x4BCount = _diagnostics.Level0x4BCount + 1,
                Last0x4BLevel = level,
                Last0x4BAtUtc = now
            };

            // Reject stale connection generations or unbound / mismatched endpoints
            if (connectionGeneration != _boundGeneration || _boundEndpointId is null)
            {
                SetSkipReasonLocked(connectionGeneration != _boundGeneration ? "stale-generation" : "no-bound-endpoint");
                snap = _diagnostics;
                goto Done;
            }

            if (!string.IsNullOrWhiteSpace(endpointId) &&
                !string.Equals(endpointId, _boundEndpointId, StringComparison.OrdinalIgnoreCase))
            {
                SetSkipReasonLocked("endpoint-mismatch");
                snap = _diagnostics;
                goto Done;
            }

            if (!_options.WindowsDuckingEnabled)
            {
                SetSkipReasonLocked("windows-ducking-off");
                snap = _diagnostics;
                goto Done;
            }

            if (_hardwareFeatureEnabled == false)
            {
                SetSkipReasonLocked("hardware-feature-off");
                snap = _diagnostics;
                goto Done;
            }

            if (_backend.IsCallActive())
            {
                if (IsActiveEpisodeLocked())
                    RestoreImmediatelyAndEndLocked("call-active");
                else
                    SetSkipReasonLocked("call-active");
                snap = _diagnostics;
                goto Done;
            }

            // Handle episode already suppressed by user's manual volume edit
            if (_episodeState == ConversationEpisodeState.SuppressedByUser)
            {
                if (level >= 8)
                {
                    EndEpisodeLocked("episode-ended-after-manual-override");
                }
                else if (level >= 3)
                {
                    _overrideResetDeadlineUtc = now.AddMilliseconds(_options.QuietRestoreMs);
                }
                else
                {
                    _overrideResetDeadlineUtc = null;
                }
                snap = _diagnostics;
                goto Done;
            }

            // Levels 8..9 => restore & end episode (never raise volume if Idle!)
            if (level >= 8)
            {
                if (!IsActiveEpisodeLocked())
                {
                    SetSkipReasonLocked("restore-ignored-idle");
                    snap = _diagnostics;
                    goto Done;
                }

                _quietDeadlineUtc = null;
                if (!VerifyStillOwnedLocked(out float currentVol))
                {
                    EnterManualOverrideLocked("manual-change-detected-on-restore");
                    snap = _diagnostics;
                    goto Done;
                }

                StartRampLocked(currentVol, _startVolume, _options.RestoreRampMs, ConversationEpisodeState.Restoring, endAfterRamp: true);
                snap = _diagnostics;
                goto Done;
            }

            // Levels 1..2 => start episode (if Idle) or keep ducked floor & cancel quiet timer
            if (level <= LowestLevel)
            {
                _quietDeadlineUtc = null;

                if (_episodeState == ConversationEpisodeState.Idle)
                {
                    if (!_backend.TryGetEndpointVolume(_boundEndpointId, out float startVol, out bool isMuted))
                    {
                        SetSkipReasonLocked("endpoint-read-failed");
                        snap = _diagnostics;
                        goto Done;
                    }

                    if (isMuted)
                    {
                        SetSkipReasonLocked("endpoint-muted");
                        snap = _diagnostics;
                        goto Done;
                    }

                    _episodeEndpointId = _boundEndpointId;
                    _episodeGeneration = _boundGeneration;
                    _startVolume = Math.Clamp(startVol, 0f, 1f);
                    _lastWrittenVolume = _startVolume;
                    _currentLevel = level;
                    _speechStartedAtUtc = now;
                    _longSpeechPauseFired = false;

                    float duckTarget = ComputeTargetVolumeLocked(level);
                    StartRampLocked(_startVolume, duckTarget, _options.DuckRampMs, ConversationEpisodeState.Ducking, endAfterRamp: false);
                }
                else
                {
                    if (!VerifyStillOwnedLocked(out float currentVol))
                    {
                        EnterManualOverrideLocked("manual-change-detected-on-level");
                        snap = _diagnostics;
                        goto Done;
                    }

                    _currentLevel = level;
                    float duckTarget = ComputeTargetVolumeLocked(level);
                    // Only start a new ramp if we are not already at/ramping to the exact same duck target
                    if (MathF.Abs(currentVol - duckTarget) > 0.002f &&
                        (!_rampActive || MathF.Abs(_rampTo - duckTarget) > 0.002f))
                    {
                        StartRampLocked(currentVol, duckTarget, _options.DuckRampMs, ConversationEpisodeState.Ducking, endAfterRamp: false);
                    }
                    else
                    {
                        _endEpisodeAfterRamp = false;
                        _episodeState = _rampActive ? ConversationEpisodeState.Ducking : ConversationEpisodeState.Ducked;
                        SyncDiagnosticsLocked();
                    }
                }

                snap = _diagnostics;
                goto Done;
            }

            // Levels 3..7 => recovery step ONLY during active episode; arms 2s quiet timer
            if (!IsActiveEpisodeLocked())
            {
                SetSkipReasonLocked("step-ignored-idle");
                snap = _diagnostics;
                goto Done;
            }

            if (!VerifyStillOwnedLocked(out float curVol))
            {
                EnterManualOverrideLocked("manual-change-detected-on-step");
                snap = _diagnostics;
                goto Done;
            }

            _currentLevel = level;
            _quietDeadlineUtc = now.AddMilliseconds(_options.QuietRestoreMs);
            float stepTarget = ComputeTargetVolumeLocked(level);
            StartRampLocked(curVol, stepTarget, Math.Min(_options.RestoreRampMs, 260), ConversationEpisodeState.Recovering, endAfterRamp: false);
            snap = _diagnostics;
        }

    Done:
        DiagnosticsChanged?.Invoke(this, snap);
    }

    public void OnExternalVolumeNotification(
        string endpointId,
        long connectionGeneration,
        float newVolume,
        bool isMuted,
        bool isAerisConversationContext)
    {
        ConversationDuckDiagnostics? notify = null;
        lock (_gate)
        {
            if (!IsActiveEpisodeLocked())
                return;
            if (connectionGeneration != _episodeGeneration ||
                !string.Equals(endpointId, _episodeEndpointId, StringComparison.OrdinalIgnoreCase))
                return;

            if (isAerisConversationContext)
            {
                _lastWrittenVolume = Math.Clamp(newVolume, 0f, 1f);
                return;
            }

            // Non-conversation context change (keyboard, Windows mixer, Aeris manual slider):
            // if volume moved outside rounding tolerance or mute was toggled, yield immediately to the user!
            bool changedVolume = float.IsNaN(_lastWrittenVolume)
                || MathF.Abs(newVolume - _lastWrittenVolume) > _options.SameVolumeTolerance;
            if (changedVolume || isMuted)
            {
                EnterManualOverrideLocked(isMuted ? "user-muted-endpoint" : "user-changed-volume");
                notify = _diagnostics;
            }
        }

        if (notify is not null)
            DiagnosticsChanged?.Invoke(this, notify);
    }

    /// <summary>
    /// Advances smooth volume ramps, 2s quiet-restore timeout, and optional long-speech pause trigger.
    /// Must be called periodically while <see cref="HasPendingTimerOrRamp"/> is true (e.g., every 20 ms)
    /// or stepped explicitly in deterministic unit tests.
    /// </summary>
    public void Tick()
    {
        ConversationDuckDiagnostics? notify = null;
        bool fireLongSpeechPause = false;

        lock (_gate)
        {
            DateTimeOffset now = _utcNow();

            if (_episodeState == ConversationEpisodeState.SuppressedByUser)
            {
                if (_overrideResetDeadlineUtc.HasValue && now >= _overrideResetDeadlineUtc.Value)
                {
                    EndEpisodeLocked("override-episode-reset");
                    notify = _diagnostics;
                }
            }
            else if (IsActiveEpisodeLocked())
            {
                // Long speech pause trigger (A02)
                if (_options.LongSpeechPauseSeconds > 0 &&
                    !_longSpeechPauseFired &&
                    _currentLevel <= LowestLevel &&
                    _speechStartedAtUtc.HasValue &&
                    (now - _speechStartedAtUtc.Value).TotalSeconds >= _options.LongSpeechPauseSeconds)
                {
                    _longSpeechPauseFired = true;
                    fireLongSpeechPause = true;
                }

                // Step smooth ramp if active
                if (_rampActive)
                {
                    if (!VerifyStillOwnedLocked(out _))
                    {
                        EnterManualOverrideLocked("manual-change-detected-mid-ramp");
                        notify = _diagnostics;
                    }
                    else
                    {
                        double elapsedMs = (now - _rampStartUtc).TotalMilliseconds;
                        double durationMs = Math.Max(1.0, _rampDuration.TotalMilliseconds);
                        double t = Math.Clamp(elapsedMs / durationMs, 0.0, 1.0);
                        // Smooth cubic ease-out when ducking, smoothstep when restoring
                        double eased = _rampTo < _rampFrom
                            ? 1.0 - Math.Pow(1.0 - t, 3.0)
                            : t * t * (3.0 - 2.0 * t);

                        float nextVol = Math.Clamp(_rampFrom + (float)((_rampTo - _rampFrom) * eased), 0f, 1f);
                        WriteEpisodeVolumeLocked(nextVol);

                        if (t >= 1.0)
                        {
                            _rampActive = false;
                            if (_endEpisodeAfterRamp)
                            {
                                EndEpisodeLocked("restored");
                            }
                            else if (_episodeState == ConversationEpisodeState.Ducking)
                            {
                                _episodeState = ConversationEpisodeState.Ducked;
                                SyncDiagnosticsLocked();
                            }
                            notify = _diagnostics;
                        }
                    }
                }

                // Check 2s quiet timeout ONLY if we are at level 3..7 and not already restoring
                if (!_rampActive &&
                    _quietDeadlineUtc.HasValue &&
                    _currentLevel > LowestLevel &&
                    now >= _quietDeadlineUtc.Value)
                {
                    _quietDeadlineUtc = null;
                    if (!VerifyStillOwnedLocked(out float currentVol))
                    {
                        EnterManualOverrideLocked("manual-change-detected-on-quiet-timeout");
                    }
                    else
                    {
                        StartRampLocked(currentVol, _startVolume, _options.RestoreRampMs, ConversationEpisodeState.Restoring, endAfterRamp: true);
                    }
                    notify = _diagnostics;
                }
            }
        }

        if (notify is not null)
            DiagnosticsChanged?.Invoke(this, notify);
        if (fireLongSpeechPause)
            LongSpeechPauseRequested?.Invoke(this, EventArgs.Empty);
    }

    private bool IsActiveEpisodeLocked() =>
        _episodeState is ConversationEpisodeState.Ducking
            or ConversationEpisodeState.Ducked
            or ConversationEpisodeState.Recovering
            or ConversationEpisodeState.Restoring;

    private float ComputeTargetVolumeLocked(int level)
    {
        int clampedLevel = Math.Clamp(level, 1, LastStepLevel);
        float ducked = _startVolume * (_options.DuckPercent / 100f);
        float recovery = RecoveryCurve[clampedLevel];
        return Math.Clamp(ducked + (_startVolume - ducked) * recovery, 0f, 1f);
    }

    private void StartRampLocked(float from, float to, int durationMs, ConversationEpisodeState nextState, bool endAfterRamp)
    {
        _rampFrom = Math.Clamp(from, 0f, 1f);
        _rampTo = Math.Clamp(to, 0f, 1f);
        _rampStartUtc = _utcNow();
        _rampDuration = TimeSpan.FromMilliseconds(Math.Max(1, durationMs));
        _rampActive = true;
        _endEpisodeAfterRamp = endAfterRamp;
        _episodeState = nextState;

        // Apply an immediate initial step (15% of transition) so ducking/restoring feels responsive on frame 0
        float initial = Math.Clamp(_rampFrom + (_rampTo - _rampFrom) * 0.15f, 0f, 1f);
        WriteEpisodeVolumeLocked(initial);
        SyncDiagnosticsLocked();
    }

    private void ReapplyCurrentLevelLocked(string reason)
    {
        if (!VerifyStillOwnedLocked(out float currentVol))
        {
            EnterManualOverrideLocked("manual-change-before-reapply");
            return;
        }
        float target = ComputeTargetVolumeLocked(_currentLevel);
        StartRampLocked(currentVol, target, 140, _episodeState, _endEpisodeAfterRamp);
        _diagnostics = _diagnostics with { LastSkipReason = null, LastVolumeApplyResult = reason };
    }

    private void RestoreImmediatelyAndEndLocked(string reason)
    {
        _rampActive = false;
        _quietDeadlineUtc = null;
        if (_episodeEndpointId is not null && VerifyStillOwnedLocked(out _))
        {
            WriteEpisodeVolumeLocked(_startVolume);
            _diagnostics = _diagnostics with { LastVolumeApplyResult = $"restored:{reason}" };
        }
        else
        {
            _diagnostics = _diagnostics with { LastSkipReason = $"restore-skipped-user-owned:{reason}" };
        }
        EndEpisodeLocked(reason);
    }

    private bool VerifyStillOwnedLocked(out float currentVolume)
    {
        currentVolume = 0f;
        if (_episodeEndpointId is null)
            return false;
        if (!_backend.TryGetEndpointVolume(_episodeEndpointId, out currentVolume, out bool isMuted))
            return false;
        if (isMuted)
            return false;
        if (float.IsNaN(_lastWrittenVolume))
            return true;
        return MathF.Abs(currentVolume - _lastWrittenVolume) <= _options.SameVolumeTolerance;
    }

    private void WriteEpisodeVolumeLocked(float targetLevel)
    {
        if (_episodeEndpointId is null) return;
        float clamped = Math.Clamp(targetLevel, 0f, 1f);
        if (_backend.TrySetEndpointVolume(_episodeEndpointId, clamped, out string res))
        {
            _lastWrittenVolume = clamped;
            _diagnostics = _diagnostics with
            {
                LastAppliedVolume = clamped,
                LastVolumeApplyResult = res,
                LastSkipReason = null
            };
        }
        else
        {
            _diagnostics = _diagnostics with
            {
                LastVolumeApplyResult = res
            };
        }
    }

    private void EnterManualOverrideLocked(string reason)
    {
        _rampActive = false;
        _quietDeadlineUtc = null;
        _endEpisodeAfterRamp = false;
        _episodeState = ConversationEpisodeState.SuppressedByUser;
        _overrideResetDeadlineUtc = _utcNow().AddSeconds(5);
        _diagnostics = _diagnostics with
        {
            EpisodeState = _episodeState,
            LastSkipReason = reason,
            CurrentTargetVolume = null
        };
    }

    private void EndEpisodeLocked(string reason)
    {
        _rampActive = false;
        _quietDeadlineUtc = null;
        _overrideResetDeadlineUtc = null;
        _endEpisodeAfterRamp = false;
        _episodeState = ConversationEpisodeState.Idle;
        _episodeEndpointId = null;
        _episodeGeneration = 0;
        _startVolume = 0f;
        _lastWrittenVolume = float.NaN;
        _currentLevel = 0;
        _speechStartedAtUtc = null;
        _longSpeechPauseFired = false;

        _diagnostics = _diagnostics with
        {
            EpisodeState = ConversationEpisodeState.Idle,
            PreDuckVolume = null,
            CurrentTargetVolume = null,
            LastVolumeApplyResult = reason
        };
    }

    private void SetSkipReasonLocked(string reason)
    {
        _diagnostics = _diagnostics with { LastSkipReason = reason };
    }

    private void SyncDiagnosticsLocked()
    {
        _diagnostics = _diagnostics with
        {
            EpisodeState = _episodeState,
            PreDuckVolume = IsActiveEpisodeLocked() ? _startVolume : null,
            CurrentTargetVolume = _rampActive ? _rampTo : (IsActiveEpisodeLocked() ? ComputeTargetVolumeLocked(_currentLevel) : null),
            LastAppliedVolume = float.IsNaN(_lastWrittenVolume) ? _diagnostics.LastAppliedVolume : _lastWrittenVolume
        };
    }
}

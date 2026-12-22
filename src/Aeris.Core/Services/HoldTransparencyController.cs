using Aeris.Core.Models;

namespace Aeris.Core.Services;

public sealed record HoldTransparencyAction(
    bool ShouldSetListeningMode,
    ListeningMode? TargetListeningMode,
    bool ShouldSetVolume,
    float? TargetVolume,
    string Reason);

/// <summary>
/// Push-to-Talk Transparency & short-press timed Transparency (15 / 30 / 60 s) controller (A01).
/// Integrates with <see cref="StateCoordinator"/> so manual volume changes or physical stem mode
/// changes are preserved on release, lost KeyUp / sleep / lock / disconnect cleanly release,
/// and models without Transparency gracefully degrade to duck-only.
/// </summary>
public sealed class HoldTransparencyController
{
    public const string LeaseSourceId = "aeris.hold-transparency";

    private readonly StateCoordinator _coordinator;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _gate = new();

    private bool _isActive;
    private bool _isTimedMode;
    private bool _changedMode;
    private bool _changedVolume;
    private long _activeGeneration;
    private DateTimeOffset? _deadlineUtc;

    public HoldTransparencyController(StateCoordinator coordinator, Func<DateTimeOffset>? utcNow = null)
    {
        _coordinator = coordinator;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public bool IsActive { get { lock (_gate) return _isActive; } }
    public DateTimeOffset? DeadlineUtc { get { lock (_gate) return _deadlineUtc; } }

    public HoldTransparencyAction BeginHold(
        DeviceCapabilities caps,
        ListeningMode? currentMode,
        float currentVolume,
        bool isMuted,
        int duckPercent = 35,
        int maxHoldWatchdogSeconds = 30)
    {
        return ActivateInternal(caps, currentMode, currentVolume, isMuted, duckPercent, isTimed: false, durationSeconds: maxHoldWatchdogSeconds);
    }

    /// <summary>Short-press quick timer: 15, 30, or 60 seconds.</summary>
    public HoldTransparencyAction TriggerTimed(
        int durationSeconds,
        DeviceCapabilities caps,
        ListeningMode? currentMode,
        float currentVolume,
        bool isMuted,
        int duckPercent = 35)
    {
        int clamped = durationSeconds switch { <= 15 => 15, <= 30 => 30, _ => 60 };
        return ActivateInternal(caps, currentMode, currentVolume, isMuted, duckPercent, isTimed: true, durationSeconds: clamped);
    }

    private HoldTransparencyAction ActivateInternal(
        DeviceCapabilities caps,
        ListeningMode? currentMode,
        float currentVolume,
        bool isMuted,
        int duckPercent,
        bool isTimed,
        int durationSeconds)
    {
        lock (_gate)
        {
            long gen = _coordinator.CurrentGeneration;
            if (_isActive && _activeGeneration == gen)
            {
                // Refresh deadline if already active
                _deadlineUtc = _utcNow().AddSeconds(durationSeconds);
                return new HoldTransparencyAction(false, null, false, null, "already-active");
            }

            _isActive = true;
            _isTimedMode = isTimed;
            _activeGeneration = gen;
            _deadlineUtc = _utcNow().AddSeconds(durationSeconds);
            _changedMode = false;
            _changedVolume = false;

            ListeningMode? targetMode = null;
            if (caps.SupportsTransparency && currentMode != ListeningMode.Transparency)
            {
                var modeLease = _coordinator.AcquireLease(
                    ManagedParameter.ListeningMode,
                    "active",
                    StateOwnerPriority.HoldTransparency,
                    LeaseSourceId,
                    isTimed ? "Timed Transparency" : "Hold Transparency",
                    (currentMode ?? ListeningMode.Off).ToString(),
                    ListeningMode.Transparency.ToString(),
                    isTimed ? $"timer-{durationSeconds}s" : "key-hold",
                    gen);
                if (modeLease.Accepted)
                {
                    targetMode = ListeningMode.Transparency;
                    _changedMode = true;
                }
            }

            float? targetVol = null;
            if (!isMuted && duckPercent is >= 10 and < 100)
            {
                float ducked = Math.Clamp(currentVolume * (duckPercent / 100f), 0f, 1f);
                var volLease = _coordinator.AcquireLease(
                    ManagedParameter.MasterVolume,
                    "active",
                    StateOwnerPriority.HoldTransparency,
                    LeaseSourceId,
                    isTimed ? "Timed Transparency" : "Hold Transparency",
                    currentVolume.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                    ducked.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                    caps.SupportsTransparency ? "transparency-duck" : "duck-only-no-transparency",
                    gen,
                    isMuted);
                if (volLease.Accepted)
                {
                    targetVol = ducked;
                    _changedVolume = true;
                }
            }

            string reason = caps.SupportsTransparency ? "activated" : "activated-duck-only";
            return new HoldTransparencyAction(targetMode.HasValue, targetMode, targetVol.HasValue, targetVol, reason);
        }
    }

    public HoldTransparencyAction Release(string reason = "key-up")
    {
        lock (_gate)
        {
            if (!_isActive)
                return new HoldTransparencyAction(false, null, false, null, "not-active");

            long gen = _activeGeneration;
            bool hadMode = _changedMode;
            bool hadVol = _changedVolume;

            _isActive = false;
            _isTimedMode = false;
            _changedMode = false;
            _changedVolume = false;
            _deadlineUtc = null;

            ListeningMode? restoreMode = null;
            if (hadMode)
            {
                var res = _coordinator.ReleaseLease(ManagedParameter.ListeningMode, "active", LeaseSourceId, gen);
                if (res.ShouldRestore && Enum.TryParse<ListeningMode>(res.RestoreValue, out var parsedMode))
                    restoreMode = parsedMode;
            }

            float? restoreVol = null;
            if (hadVol)
            {
                var res = _coordinator.ReleaseLease(ManagedParameter.MasterVolume, "active", LeaseSourceId, gen);
                if (res.ShouldRestore && float.TryParse(res.RestoreValue, System.Globalization.CultureInfo.InvariantCulture, out float parsedVol))
                    restoreVol = Math.Clamp(parsedVol, 0f, 1f);
            }

            return new HoldTransparencyAction(restoreMode.HasValue, restoreMode, restoreVol.HasValue, restoreVol, $"released:{reason}");
        }
    }

    public HoldTransparencyAction? CheckTimeout()
    {
        lock (_gate)
        {
            if (!_isActive || !_deadlineUtc.HasValue) return null;
            if (_utcNow() < _deadlineUtc.Value) return null;
        }
        return Release(_isTimedMode ? "timer-expired" : "lost-keyup-watchdog");
    }

    public HoldTransparencyAction OnSafetyInterrupt(string reason) => Release(reason);
}

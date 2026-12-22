using Aeris.Core.Models;

namespace Aeris.Core.Services;

public enum ManagedParameter
{
    ListeningMode = 0,
    MasterVolume = 1,
    AppSessionVolume = 2,
    ConversationAwareness = 3,
    MicrophoneMode = 4,
    AdaptiveStrength = 5,
    CustomEq = 6
}

public enum StateOwnerPriority
{
    Base = 0,
    Schedule = 20,
    AppProfile = 40,
    Call = 60,
    HoldTransparency = 80,
    Manual = 100
}

public sealed record ParameterLease(
    ManagedParameter Parameter,
    string ScopeKey,
    StateOwnerPriority Owner,
    string SourceId,
    string OriginalValue,
    string LastAppliedValue,
    long ConnectionGeneration,
    DateTimeOffset AcquiredAtUtc);

public sealed record AutomationAuditEntry(
    Guid Id,
    DateTimeOffset TimestampUtc,
    string RuleId,
    string SourceName,
    ManagedParameter Parameter,
    string ScopeKey,
    string PreviousValue,
    string NewValue,
    string Reason,
    long ConnectionGeneration,
    bool Undone = false);

public sealed record LeaseApplyResult(
    bool Accepted,
    string Reason,
    string? ValueToApply,
    Guid? AuditEntryId = null);

public sealed record LeaseReleaseResult(
    bool ShouldRestore,
    string Reason,
    string? RestoreValue);

/// <summary>
/// Single authoritative state coordinator for conflicting Aeris automations, calls,
/// hold-transparency, scenario profiles, and manual user actions (A06 + A07).
/// Guarantees: manual priority always wins, duck factors never multiply, stale snapshots
/// never overwrite manual edits, and disconnect invalidates old generation leases.
/// </summary>
public sealed class StateCoordinator
{
    private const int MaxAuditEntries = 100;

    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _gate = new();
    private readonly Dictionary<(ManagedParameter Param, string Scope), List<ParameterLease>> _leases = new();
    private readonly Dictionary<(ManagedParameter Param, string Scope), (string Value, long Generation, DateTimeOffset AtUtc)> _manualOverrides = new();
    private readonly LinkedList<AutomationAuditEntry> _auditLog = new();
    private readonly HashSet<string> _disabledRules = new(StringComparer.OrdinalIgnoreCase);

    private long _currentGeneration = 1;
    private DateTimeOffset? _rulesPausedUntilUtc;

    public StateCoordinator(Func<DateTimeOffset>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public long CurrentGeneration { get { lock (_gate) return _currentGeneration; } }

    public bool AreRulesPaused
    {
        get
        {
            lock (_gate)
            {
                if (!_rulesPausedUntilUtc.HasValue) return false;
                if (_utcNow() >= _rulesPausedUntilUtc.Value)
                {
                    _rulesPausedUntilUtc = null;
                    return false;
                }
                return true;
            }
        }
    }

    public DateTimeOffset? RulesPausedUntilUtc { get { lock (_gate) return _rulesPausedUntilUtc; } }

    public void PauseAutomations(TimeSpan duration)
    {
        lock (_gate)
        {
            _rulesPausedUntilUtc = _utcNow() + duration;
        }
    }

    public void ResumeAutomations()
    {
        lock (_gate) _rulesPausedUntilUtc = null;
    }

    public void DisableRule(string ruleId)
    {
        if (string.IsNullOrWhiteSpace(ruleId)) return;
        lock (_gate) _disabledRules.Add(ruleId);
    }

    public void EnableRule(string ruleId)
    {
        if (string.IsNullOrWhiteSpace(ruleId)) return;
        lock (_gate) _disabledRules.Remove(ruleId);
    }

    public bool IsRuleDisabled(string ruleId)
    {
        lock (_gate) return _disabledRules.Contains(ruleId);
    }

    /// <summary>
    /// Advances connection generation (disconnect / pair switch / sleep), expiring all active leases
    /// so delayed callbacks from the previous pair can never overwrite the new one.
    /// </summary>
    public long AdvanceGeneration()
    {
        lock (_gate)
        {
            _currentGeneration++;
            _leases.Clear();
            _manualOverrides.Clear();
            return _currentGeneration;
        }
    }

    /// <summary>
    /// Records a manual change by the user (physical AirPods stem, UI click, keyboard volume).
    /// Immediately marks the parameter as manually owned so ending an active call/profile/hold
    /// will NOT overwrite the user's explicit choice!
    /// </summary>
    public void RecordManualOverride(ManagedParameter param, string scopeKey, string userValue, long? generation = null)
    {
        string scope = scopeKey ?? string.Empty;
        lock (_gate)
        {
            long gen = generation ?? _currentGeneration;
            if (gen != _currentGeneration) return;
            _manualOverrides[(param, scope)] = (userValue, gen, _utcNow());
        }
    }

    public void ClearManualOverride(ManagedParameter param, string scopeKey)
    {
        lock (_gate) _manualOverrides.Remove((param, scopeKey ?? string.Empty));
    }

    public bool HasManualOverride(ManagedParameter param, string scopeKey)
    {
        lock (_gate)
            return _manualOverrides.TryGetValue((param, scopeKey ?? string.Empty), out var ov) && ov.Generation == _currentGeneration;
    }

    /// <summary>
    /// Requests ownership of a parameter for a rule, call, profile, or hold action.
    /// Respects priority hierarchy, mute/paused rules, and manual overrides.
    /// </summary>
    public LeaseApplyResult AcquireLease(
        ManagedParameter param,
        string scopeKey,
        StateOwnerPriority owner,
        string sourceId,
        string sourceName,
        string currentValue,
        string desiredValue,
        string reason,
        long? generation = null,
        bool isMuted = false)
    {
        string scope = scopeKey ?? string.Empty;
        lock (_gate)
        {
            long gen = generation ?? _currentGeneration;
            if (gen != _currentGeneration)
                return new LeaseApplyResult(false, "stale-generation", null);

            if (param is ManagedParameter.MasterVolume or ManagedParameter.AppSessionVolume && isMuted)
                return new LeaseApplyResult(false, "endpoint-muted", null);

            bool isAutomated = owner < StateOwnerPriority.HoldTransparency;
            if (isAutomated && AreRulesPausedUnlocked())
                return new LeaseApplyResult(false, "automations-paused", null);
            if (isAutomated && _disabledRules.Contains(sourceId))
                return new LeaseApplyResult(false, "rule-disabled", null);

            var key = (param, scope);

            // Manual override beats all lower-priority automations until cleared or generation changes
            if (owner < StateOwnerPriority.Manual &&
                _manualOverrides.TryGetValue(key, out var man) &&
                man.Generation == _currentGeneration)
            {
                return new LeaseApplyResult(false, "manual-priority-active", null);
            }

            if (!_leases.TryGetValue(key, out var list))
            {
                list = [];
                _leases[key] = list;
            }

            // Check if a strictly higher-priority owner currently holds this parameter
            var highestExisting = list.OrderByDescending(l => l.Owner).FirstOrDefault();
            string baselineOriginal = list.Count > 0 ? list[0].OriginalValue : currentValue;

            // Update or add this source's lease
            list.RemoveAll(l => string.Equals(l.SourceId, sourceId, StringComparison.OrdinalIgnoreCase));
            var lease = new ParameterLease(param, scope, owner, sourceId, baselineOriginal, desiredValue, gen, _utcNow());
            list.Add(lease);

            if (highestExisting is not null && highestExisting.Owner > owner)
            {
                // Recorded in stack, but higher priority owner remains in control (prevents double-ducking or clobbering!)
                return new LeaseApplyResult(false, $"held-by-higher-priority:{highestExisting.Owner}", null);
            }

            var entry = new AutomationAuditEntry(
                Guid.NewGuid(),
                _utcNow(),
                sourceId,
                sourceName,
                param,
                scope,
                currentValue,
                desiredValue,
                reason,
                gen);
            AppendAuditLocked(entry);

            return new LeaseApplyResult(true, "applied", desiredValue, entry.Id);
        }
    }

    /// <summary>
    /// Releases a source's lease and computes whether the parameter should restore to the next active
    /// lower-priority lease or original baseline — NEVER overwriting a manual user change!
    /// </summary>
    public LeaseReleaseResult ReleaseLease(
        ManagedParameter param,
        string scopeKey,
        string sourceId,
        long? generation = null)
    {
        string scope = scopeKey ?? string.Empty;
        lock (_gate)
        {
            long gen = generation ?? _currentGeneration;
            if (gen != _currentGeneration)
                return new LeaseReleaseResult(false, "stale-generation", null);

            var key = (param, scope);
            if (!_leases.TryGetValue(key, out var list))
                return new LeaseReleaseResult(false, "no-active-lease", null);

            var removed = list.FirstOrDefault(l => string.Equals(l.SourceId, sourceId, StringComparison.OrdinalIgnoreCase));
            if (removed is null)
                return new LeaseReleaseResult(false, "source-not-found", null);

            list.Remove(removed);

            // If user made a manual change during the lease, NEVER restore over the user's choice!
            if (_manualOverrides.TryGetValue(key, out var man) && man.Generation == _currentGeneration)
            {
                if (list.Count == 0) _leases.Remove(key);
                return new LeaseReleaseResult(false, "preserved-manual-override", null);
            }

            // If another lower-priority lease is still active (e.g., Call ended while Music profile is still active), hand back to it!
            if (list.Count > 0)
            {
                var nextOwner = list.OrderByDescending(l => l.Owner).First();
                return new LeaseReleaseResult(true, $"fallback-to:{nextOwner.SourceId}", nextOwner.LastAppliedValue);
            }

            _leases.Remove(key);
            return new LeaseReleaseResult(true, "restored-baseline", removed.OriginalValue);
        }
    }

    /// <summary>
    /// Computes single non-compounded attenuation factor across active duck sources (A06).
    /// Returns the strongest single factor (minimum multiplier), never multiplying them together!
    /// </summary>
    public static float CombineDuckFactorsWithoutCompounding(params float[] activeFactors)
    {
        float minFactor = 1.0f;
        foreach (float f in activeFactors)
        {
            float clamped = Math.Clamp(f, 0.05f, 1.0f);
            if (clamped < minFactor)
                minFactor = clamped;
        }
        return minFactor;
    }

    public IReadOnlyList<AutomationAuditEntry> GetAuditHistory(int maxCount = 30)
    {
        lock (_gate)
        {
            return _auditLog.Take(Math.Clamp(maxCount, 1, MaxAuditEntries)).ToList();
        }
    }

    public AutomationAuditEntry? GetLatestChange()
    {
        lock (_gate) return _auditLog.First?.Value;
    }

    /// <summary>
    /// Targeted Undo for a specific audit entry (A07): releases that rule's lease and returns the previous value to restore.
    /// </summary>
    public LeaseReleaseResult UndoAuditEntry(Guid entryId)
    {
        lock (_gate)
        {
            var node = _auditLog.First;
            while (node is not null)
            {
                if (node.Value.Id == entryId)
                {
                    var e = node.Value;
                    if (e.Undone)
                        return new LeaseReleaseResult(false, "already-undone", null);
                    if (e.ConnectionGeneration != _currentGeneration)
                        return new LeaseReleaseResult(false, "stale-generation", null);

                    node.Value = e with { Undone = true };
                    var key = (e.Parameter, e.ScopeKey);
                    if (_leases.TryGetValue(key, out var list))
                    {
                        list.RemoveAll(l => string.Equals(l.SourceId, e.RuleId, StringComparison.OrdinalIgnoreCase));
                        if (list.Count == 0) _leases.Remove(key);
                    }
                    return new LeaseReleaseResult(true, "undone", e.PreviousValue);
                }
                node = node.Next;
            }
            return new LeaseReleaseResult(false, "entry-not-found", null);
        }
    }

    private bool AreRulesPausedUnlocked()
    {
        if (!_rulesPausedUntilUtc.HasValue) return false;
        if (_utcNow() >= _rulesPausedUntilUtc.Value)
        {
            _rulesPausedUntilUtc = null;
            return false;
        }
        return true;
    }

    private void AppendAuditLocked(AutomationAuditEntry entry)
    {
        _auditLog.AddFirst(entry);
        while (_auditLog.Count > MaxAuditEntries)
            _auditLog.RemoveLast();
    }
}

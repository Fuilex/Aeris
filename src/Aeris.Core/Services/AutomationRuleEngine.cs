using Aeris.Core.Models;

namespace Aeris.Core.Services;

public sealed record AutomationContextSnapshot(
    bool IsConnected,
    string? BluetoothAddress,
    EarDetectionState EarLeft,
    EarDetectionState EarRight,
    int? LowestBatteryPercent,
    bool IsCallActive,
    IReadOnlyCollection<string> ActiveAudioAppIds,
    DateTimeOffset LocalNow,
    ListeningMode? CurrentListeningMode);

public sealed record RuleEvaluationAction(
    string RuleId,
    string RuleName,
    bool IsEntering,
    ListeningMode? TargetListeningMode,
    string? TargetProfileId,
    string Reason);

/// <summary>
/// Evaluates strictly local scriptless rules (A05) with enter/exit debounce delays,
/// cooldowns, exclusions, dry-run preview without applying, priority ordering, and anti-loop guard.
/// </summary>
public sealed class AutomationRuleEngine
{
    private readonly StateCoordinator _coordinator;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _gate = new();

    private readonly Dictionary<string, DateTimeOffset> _conditionFirstTrueUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _conditionFirstFalseUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _lastFiredUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _activeRuleIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _isEvaluating;

    public AutomationRuleEngine(StateCoordinator coordinator, Func<DateTimeOffset>? utcNow = null)
    {
        _coordinator = coordinator;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public IReadOnlyCollection<string> ActiveRuleIds { get { lock (_gate) return _activeRuleIds.ToList(); } }

    public IReadOnlyList<RuleEvaluationAction> Preview(
        IReadOnlyList<AutomationRule> rules,
        AutomationContextSnapshot ctx)
    {
        var list = new List<RuleEvaluationAction>();
        foreach (var rule in rules.Where(r => r.IsEnabled).OrderByDescending(r => r.Priority))
        {
            if (MatchesCondition(rule, ctx))
            {
                list.Add(new RuleEvaluationAction(
                    rule.Id, rule.Name, IsEntering: true, rule.SetListeningMode, rule.TargetProfileId, "preview-match"));
            }
        }
        return list;
    }

    public IReadOnlyList<RuleEvaluationAction> Evaluate(
        IReadOnlyList<AutomationRule> rules,
        AutomationContextSnapshot ctx)
    {
        var actions = new List<RuleEvaluationAction>();
        lock (_gate)
        {
            // Anti-loop guard: an action triggered by evaluation can never re-enter Evaluate synchronously!
            if (_isEvaluating || _coordinator.AreRulesPaused)
                return actions;

            _isEvaluating = true;
            try
            {
                DateTimeOffset now = _utcNow();
                foreach (var rule in rules.Where(r => r.IsEnabled).OrderByDescending(r => r.Priority))
                {
                    if (_coordinator.IsRuleDisabled(rule.Id))
                        continue;

                    bool matched = MatchesCondition(rule, ctx);
                    bool isActive = _activeRuleIds.Contains(rule.Id);

                    if (matched)
                    {
                        _conditionFirstFalseUtc.Remove(rule.Id);
                        if (isActive) continue;

                        if (!_conditionFirstTrueUtc.TryGetValue(rule.Id, out var firstTrue))
                        {
                            firstTrue = now;
                            _conditionFirstTrueUtc[rule.Id] = firstTrue;
                        }

                        if ((now - firstTrue).TotalSeconds < Math.Max(0, rule.EnterDelaySeconds))
                            continue;

                        if (_lastFiredUtc.TryGetValue(rule.Id, out var lastFired) &&
                            (now - lastFired).TotalSeconds < Math.Max(0, rule.CooldownSeconds))
                            continue;

                        _activeRuleIds.Add(rule.Id);
                        _lastFiredUtc[rule.Id] = now;

                        if (rule.SetListeningMode.HasValue)
                        {
                            var owner = rule.Trigger == AutomationTriggerKind.CallActive
                                ? StateOwnerPriority.Call
                                : rule.Trigger == AutomationTriggerKind.TimeWindow
                                    ? StateOwnerPriority.Schedule
                                    : StateOwnerPriority.AppProfile;

                            var res = _coordinator.AcquireLease(
                                ManagedParameter.ListeningMode,
                                "active",
                                owner,
                                rule.Id,
                                rule.Name,
                                (ctx.CurrentListeningMode ?? ListeningMode.Off).ToString(),
                                rule.SetListeningMode.Value.ToString(),
                                $"rule:{rule.Trigger}");

                            if (res.Accepted)
                            {
                                actions.Add(new RuleEvaluationAction(
                                    rule.Id, rule.Name, IsEntering: true, rule.SetListeningMode, rule.TargetProfileId, "entered"));
                            }
                        }
                        else if (!string.IsNullOrWhiteSpace(rule.TargetProfileId))
                        {
                            actions.Add(new RuleEvaluationAction(
                                rule.Id, rule.Name, IsEntering: true, null, rule.TargetProfileId, "profile-entered"));
                        }
                    }
                    else
                    {
                        _conditionFirstTrueUtc.Remove(rule.Id);
                        if (!isActive) continue;

                        if (!_conditionFirstFalseUtc.TryGetValue(rule.Id, out var firstFalse))
                        {
                            firstFalse = now;
                            _conditionFirstFalseUtc[rule.Id] = firstFalse;
                        }

                        if ((now - firstFalse).TotalSeconds < Math.Max(0, rule.ExitDelaySeconds))
                            continue;

                        _activeRuleIds.Remove(rule.Id);
                        _conditionFirstFalseUtc.Remove(rule.Id);

                        if (rule.RestoreOnExit && rule.SetListeningMode.HasValue)
                        {
                            var rel = _coordinator.ReleaseLease(ManagedParameter.ListeningMode, "active", rule.Id);
                            if (rel.ShouldRestore && Enum.TryParse<ListeningMode>(rel.RestoreValue, out var restored))
                            {
                                actions.Add(new RuleEvaluationAction(
                                    rule.Id, rule.Name, IsEntering: false, restored, null, rel.Reason));
                            }
                        }
                        else
                        {
                            actions.Add(new RuleEvaluationAction(
                                rule.Id, rule.Name, IsEntering: false, null, rule.TargetProfileId, "exited"));
                        }
                    }
                }
            }
            finally
            {
                _isEvaluating = false;
            }
        }
        return actions;
    }

    public void Reset()
    {
        lock (_gate)
        {
            _conditionFirstTrueUtc.Clear();
            _conditionFirstFalseUtc.Clear();
            _activeRuleIds.Clear();
        }
    }

    private static bool MatchesCondition(AutomationRule rule, AutomationContextSnapshot ctx)
    {
        if (!ctx.IsConnected)
            return false;

        if (!string.IsNullOrWhiteSpace(rule.RequiredPairAddress) &&
            !string.Equals(AppSettings.NormalizePairKey(rule.RequiredPairAddress), AppSettings.NormalizePairKey(ctx.BluetoothAddress), StringComparison.OrdinalIgnoreCase))
            return false;

        if (rule.ExcludedApps.Count > 0 &&
            ctx.ActiveAudioAppIds.Any(a => rule.ExcludedApps.Any(ex => a.Contains(ex, StringComparison.OrdinalIgnoreCase))))
            return false;

        return rule.Trigger switch
        {
            AutomationTriggerKind.Connected => ctx.IsConnected,
            AutomationTriggerKind.CallActive => ctx.IsCallActive,
            AutomationTriggerKind.EarState => rule.RequiredEarState.HasValue &&
                (ctx.EarLeft == rule.RequiredEarState.Value || ctx.EarRight == rule.RequiredEarState.Value),
            AutomationTriggerKind.BatteryBelow => rule.BatteryThresholdPercent.HasValue &&
                ctx.LowestBatteryPercent.HasValue &&
                ctx.LowestBatteryPercent.Value <= rule.BatteryThresholdPercent.Value,
            AutomationTriggerKind.AppAudioActive => !string.IsNullOrWhiteSpace(rule.TriggerAppId) &&
                ctx.ActiveAudioAppIds.Any(a => a.Contains(rule.TriggerAppId, StringComparison.OrdinalIgnoreCase)),
            AutomationTriggerKind.TimeWindow => MatchesTimeWindow(rule.TimeStartHour, rule.TimeEndHour, ctx.LocalNow.Hour),
            _ => false
        };
    }

    private static bool MatchesTimeWindow(int? startHour, int? endHour, int currentHour)
    {
        if (!startHour.HasValue || !endHour.HasValue) return false;
        int s = Math.Clamp(startHour.Value, 0, 23);
        int e = Math.Clamp(endHour.Value, 0, 23);
        return s <= e
            ? currentHour >= s && currentHour < e
            : currentHour >= s || currentHour < e;
    }
}

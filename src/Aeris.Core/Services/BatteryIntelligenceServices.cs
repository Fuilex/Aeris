using System.Text.Json;
using Aeris.Core.Models;

namespace Aeris.Core.Services;

// ─────────────────────────── A18: Battery Runtime Forecast ───────────────────────────

public sealed record BatteryDrainSample(
    DateTimeOffset TimestampUtc,
    int Percent,
    ListeningMode Mode,
    BatteryDataSource Source,
    bool IsCharging);

public sealed record BatteryForecastResult(
    bool HasEnoughData,
    int? MinMinutesRemaining,
    int? MaxMinutesRemaining,
    double? DrainPercentPerHour,
    string StatusText,
    int ValidIntervalCount);

/// <summary>
/// Local battery runtime estimator (A18). Filters charging intervals, short gaps (&lt; 5 min),
/// source switches (BLE vs AACP), and anomalous spikes. Reports honest range or "Collecting data".
/// Never pretends to diagnose hardware battery health/wear.
/// </summary>
public sealed class BatteryForecastService
{
    private readonly List<BatteryDrainSample> _samples = [];
    public bool IsEnabled { get; set; } = true;

    public void AddSample(BatteryDrainSample sample)
    {
        if (!IsEnabled) return;
        if (sample.Percent is < 0 or > 100) return;
        _samples.Add(sample);
        if (_samples.Count > 500)
            _samples.RemoveRange(0, _samples.Count - 500);
    }

    public void ClearHistory() => _samples.Clear();

    public BatteryForecastResult Estimate(int currentPercent, ListeningMode currentMode)
    {
        if (!IsEnabled)
            return new BatteryForecastResult(false, null, null, null, "Forecast disabled", 0);
        if (currentPercent <= 0)
            return new BatteryForecastResult(false, 0, 0, null, "Battery depleted", 0);

        var ratesPerHour = new List<double>();
        for (int i = 1; i < _samples.Count; i++)
        {
            var prev = _samples[i - 1];
            var cur = _samples[i];
            if (prev.IsCharging || cur.IsCharging) continue;
            if (prev.Source != cur.Source) continue; // Ignore BLE <-> AACP jump
            if (prev.Mode != currentMode || cur.Mode != currentMode) continue;

            double hours = (cur.TimestampUtc - prev.TimestampUtc).TotalHours;
            if (hours < (5.0 / 60.0) || hours > 6.0) continue; // Ignore < 5 min or > 6 h gaps

            int drop = prev.Percent - cur.Percent;
            if (drop <= 0) continue; // Ignore flat/upward jitter
            double rate = drop / hours;
            if (rate is < 2.0 or > 80.0) continue; // Ignore unrealistic telemetry spikes

            ratesPerHour.Add(rate);
        }

        if (ratesPerHour.Count < 3)
        {
            return new BatteryForecastResult(false, null, null, null, "Collecting data", ratesPerHour.Count);
        }

        ratesPerHour.Sort();
        double median = ratesPerHour[ratesPerHour.Count / 2];
        double lowRate = ratesPerHour[Math.Max(0, ratesPerHour.Count / 4)];
        double highRate = ratesPerHour[Math.Min(ratesPerHour.Count - 1, (ratesPerHour.Count * 3) / 4)];
        // Ensure a realistic range band (+/- 12%)
        lowRate = Math.Min(lowRate, median * 0.88);
        highRate = Math.Max(highRate, median * 1.12);

        int minMins = Math.Max(1, (int)Math.Round((currentPercent / highRate) * 60.0));
        int maxMins = Math.Max(minMins, (int)Math.Round((currentPercent / lowRate) * 60.0));

        return new BatteryForecastResult(
            true,
            minMins,
            maxMins,
            median,
            $"~{FormatHm(minMins)}–{FormatHm(maxMins)} ({currentMode})",
            ratesPerHour.Count);
    }

    private static string FormatHm(int totalMinutes) =>
        totalMinutes >= 60 ? $"{totalMinutes / 60}h {totalMinutes % 60}m" : $"{totalMinutes}m";
}

// ─────────────────────────── A19: Smart Battery Alerts ───────────────────────────

public sealed record BatteryAlertEvent(string Kind, string Message);

/// <summary>
/// Smart battery alert evaluator with hysteresis, separate bud/case thresholds,
/// and sustained L/R imbalance detection that accounts for single-bud use and forced mic side (A19).
/// </summary>
public sealed class BatteryAlertEngine
{
    private bool _budLowLatched;
    private bool _caseLowLatched;
    private bool _imbalanceLatched;
    private DateTimeOffset? _imbalanceStartUtc;

    public int BudLowThreshold { get; set; } = 20;
    public int CaseLowThreshold { get; set; } = 15;
    public int HysteresisPercent { get; set; } = 5;
    public int ImbalanceThresholdPercent { get; set; } = 15;
    public TimeSpan ImbalanceSustainDuration { get; set; } = TimeSpan.FromMinutes(15);

    public IReadOnlyList<BatteryAlertEvent> Evaluate(
        BatteryStatus battery,
        bool isOverEar,
        EarDetectionState leftEar,
        EarDetectionState rightEar,
        MicrophoneMode micMode,
        DateTimeOffset nowUtc)
    {
        var alerts = new List<BatteryAlertEvent>();

        int? lowestBud = battery.LowestActivePercent(isOverEar);
        if (lowestBud.HasValue)
        {
            if (!_budLowLatched && lowestBud.Value <= BudLowThreshold)
            {
                _budLowLatched = true;
                alerts.Add(new("bud-low", $"AirPods battery low ({lowestBud.Value}%)."));
            }
            else if (_budLowLatched && lowestBud.Value >= BudLowThreshold + HysteresisPercent)
            {
                _budLowLatched = false;
            }
        }

        if (!isOverEar && battery.CasePercent.HasValue && !battery.IsCaseCharging)
        {
            int c = battery.CasePercent.Value;
            if (!_caseLowLatched && c <= CaseLowThreshold)
            {
                _caseLowLatched = true;
                alerts.Add(new("case-low", $"Charging case battery low ({c}%). Remember to charge the case."));
            }
            else if (_caseLowLatched && c >= CaseLowThreshold + HysteresisPercent)
            {
                _caseLowLatched = false;
            }
        }

        // Sustained L/R imbalance: ONLY when BOTH buds are actively worn, neither charging, and mic isn't forced to one side
        bool bothWorn = !isOverEar && leftEar == EarDetectionState.InEar && rightEar == EarDetectionState.InEar;
        bool singleSideMic = micMode is MicrophoneMode.AlwaysLeft or MicrophoneMode.AlwaysRight;
        if (bothWorn && !singleSideMic &&
            battery.LeftPercent.HasValue && battery.RightPercent.HasValue &&
            !battery.IsLeftCharging && !battery.IsRightCharging)
        {
            int diff = Math.Abs(battery.LeftPercent.Value - battery.RightPercent.Value);
            if (diff >= ImbalanceThresholdPercent)
            {
                _imbalanceStartUtc ??= nowUtc;
                if (!_imbalanceLatched && (nowUtc - _imbalanceStartUtc.Value) >= ImbalanceSustainDuration)
                {
                    _imbalanceLatched = true;
                    alerts.Add(new("lr-imbalance",
                        $"Sustained L/R charge difference ({battery.LeftPercent}% vs {battery.RightPercent}%). Could reflect mic load or usage."));
                }
            }
            else
            {
                _imbalanceStartUtc = null;
                if (diff <= ImbalanceThresholdPercent - 5) _imbalanceLatched = false;
            }
        }
        else
        {
            _imbalanceStartUtc = null;
        }

        return alerts;
    }
}

// ─────────────────────────── A20: Charging & Case Seating Check ───────────────────────────

public sealed record ChargingCheckResult(
    bool SeatingWarningActive,
    string? SeatingWarningMessage,
    bool TargetChargeReached,
    string? TargetChargeMessage);

/// <summary>
/// Detects poor bud seating in the charging case using fresh opposite-bud telemetry and optional target charge alert (A20).
/// Does not claim hardware charge limiting.
/// </summary>
public sealed class ChargingCheckEngine
{
    private DateTimeOffset? _mismatchStartUtc;
    private bool _targetAlertLatched;

    public int? TargetChargePercent { get; set; } // e.g. 80 or null (disabled)
    public TimeSpan SeatingSustainDuration { get; set; } = TimeSpan.FromMinutes(3);

    public ChargingCheckResult Evaluate(
        BatteryStatus battery,
        EarDetectionState leftEar,
        EarDetectionState rightEar,
        DateTimeOffset nowUtc)
    {
        bool seatingWarn = false;
        string? seatingMsg = null;

        bool freshBoth = battery.LeftUpdatedAt.HasValue && battery.RightUpdatedAt.HasValue &&
                         (nowUtc - battery.LeftUpdatedAt.Value) <= TimeSpan.FromMinutes(2) &&
                         (nowUtc - battery.RightUpdatedAt.Value) <= TimeSpan.FromMinutes(2);

        bool bothInCase = leftEar == EarDetectionState.InCase && rightEar == EarDetectionState.InCase;
        bool oneChargingOnly = battery.IsLeftCharging ^ battery.IsRightCharging;
        int? nonChargingPct = battery.IsLeftCharging ? battery.RightPercent : battery.LeftPercent;

        if (freshBoth && bothInCase && oneChargingOnly && nonChargingPct is < 95)
        {
            _mismatchStartUtc ??= nowUtc;
            if ((nowUtc - _mismatchStartUtc.Value) >= SeatingSustainDuration)
            {
                seatingWarn = true;
                string side = battery.IsLeftCharging ? "Right" : "Left";
                seatingMsg = $"{side} AirPod is in the case ({nonChargingPct}%) but not charging — check case contact.";
            }
        }
        else
        {
            _mismatchStartUtc = null;
        }

        bool targetHit = false;
        string? targetMsg = null;
        if (TargetChargePercent is int target && target is >= 50 and <= 100)
        {
            int? minChargingPct = null;
            if (battery.IsLeftCharging && battery.LeftPercent.HasValue) minChargingPct = battery.LeftPercent.Value;
            if (battery.IsRightCharging && battery.RightPercent.HasValue)
                minChargingPct = minChargingPct.HasValue ? Math.Min(minChargingPct.Value, battery.RightPercent.Value) : battery.RightPercent.Value;
            if (battery.IsSingleCharging && battery.SinglePercent.HasValue) minChargingPct = battery.SinglePercent.Value;

            if (minChargingPct.HasValue && minChargingPct.Value >= target && !_targetAlertLatched)
            {
                _targetAlertLatched = true;
                targetHit = true;
                targetMsg = $"AirPods reached {minChargingPct.Value}% (target {target}%). Reminder only — AirPods charge control is managed by Apple firmware.";
            }
            else if (!minChargingPct.HasValue || minChargingPct.Value < target - 5)
            {
                _targetAlertLatched = false;
            }
        }

        return new ChargingCheckResult(seatingWarn, seatingMsg, targetHit, targetMsg);
    }
}

// ─────────────────────────── A21: Local Usage History ───────────────────────────

public sealed class DailyUsageRecord
{
    public string DateKey { get; set; } = string.Empty; // yyyy-MM-dd
    public double WearSeconds { get; set; }
    public double PlaybackSeconds { get; set; }
    public double CallSeconds { get; set; }
    public double AncSeconds { get; set; }
    public double TransparencySeconds { get; set; }
    public double AdaptiveSeconds { get; set; }
}

/// <summary>
/// Local privacy-respecting usage statistics (A21). Tracks only aggregate durations by day/week.
/// Strictly zero track names, zero voice/audio, zero health/HR data, zero invented dB readings.
/// </summary>
public sealed class UsageHistoryService
{
    private readonly Dictionary<string, DailyUsageRecord> _byDay = new(StringComparer.Ordinal);

    public bool IsEnabled { get; set; } = true;

    public void RecordTick(
        DateTimeOffset localNow,
        double deltaSeconds,
        bool isWorn,
        bool isPlayingAudio,
        bool isInCall,
        ListeningMode? activeMode)
    {
        if (!IsEnabled || deltaSeconds <= 0 || deltaSeconds > 120) return;

        string key = localNow.ToString("yyyy-MM-dd");
        if (!_byDay.TryGetValue(key, out var rec))
        {
            rec = new DailyUsageRecord { DateKey = key };
            _byDay[key] = rec;
        }

        if (isWorn) rec.WearSeconds += deltaSeconds;
        if (isPlayingAudio) rec.PlaybackSeconds += deltaSeconds;
        if (isInCall) rec.CallSeconds += deltaSeconds;
        if (activeMode == ListeningMode.NoiseCancellation) rec.AncSeconds += deltaSeconds;
        else if (activeMode == ListeningMode.Transparency) rec.TransparencySeconds += deltaSeconds;
        else if (activeMode == ListeningMode.Adaptive) rec.AdaptiveSeconds += deltaSeconds;
    }

    public IReadOnlyList<DailyUsageRecord> GetRecentDays(int days = 7) =>
        _byDay.Values.OrderByDescending(x => x.DateKey, StringComparer.Ordinal).Take(Math.Clamp(days, 1, 90)).ToList();

    public string ExportJson() =>
        JsonSerializer.Serialize(new { SchemaVersion = 1, Days = GetRecentDays(90) }, new JsonSerializerOptions { WriteIndented = true });

    public void ClearAll() => _byDay.Clear();
}

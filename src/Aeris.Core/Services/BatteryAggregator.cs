using Aeris.Core.Models;

namespace Aeris.Core.Services;

public sealed class BatteryAggregator
{
    private readonly object _gate = new();
    private BatteryStatus _current = BatteryStatus.Empty;
    private bool _lowBatteryAlertSentForCurrentCycle;

    public BatteryStatus Current { get { lock (_gate) return _current; } }

    public void Reset()
    {
        lock (_gate)
        {
            _current = BatteryStatus.Empty;
            _lowBatteryAlertSentForCurrentCycle = false;
        }
    }

    public BatteryStatus ApplyAacpReading(
        int? left, int? right, int? casePct, int? single,
        bool leftChg, bool rightChg, bool caseChg, bool singleChg,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            int? lastKnownCase = casePct ?? _current.LastKnownCasePercent;
            DateTimeOffset? lastKnownCaseAt = casePct.HasValue ? now : _current.LastKnownCaseUpdatedAt;

            _current = new BatteryStatus
            {
                LeftPercent = left,
                RightPercent = right,
                CasePercent = casePct,
                SinglePercent = single,
                IsLeftCharging = leftChg,
                IsRightCharging = rightChg,
                IsCaseCharging = caseChg,
                IsSingleCharging = singleChg,
                LastKnownCasePercent = lastKnownCase,
                LastKnownCaseUpdatedAt = lastKnownCaseAt,
                PrecisionStep = 1,
                Source = BatteryDataSource.Aacp,
                UpdatedAt = now
            };
            return _current;
        }
    }

    public BatteryStatus ApplyBleContinuityReading(
        int? left, int? right, int? casePct,
        bool leftChg, bool rightChg, bool caseChg,
        bool isOverEar,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            // Do not downgrade fresh AACP 1%-step reading unless it is stale (> 45s)
            if (_current.Source == BatteryDataSource.Aacp && (now - _current.UpdatedAt) < TimeSpan.FromSeconds(45))
            {
                if (casePct.HasValue && !_current.CasePercent.HasValue)
                {
                    _current = _current with
                    {
                        LastKnownCasePercent = casePct,
                        LastKnownCaseUpdatedAt = now
                    };
                }
                return _current;
            }

            int? lastKnownCase = casePct ?? _current.LastKnownCasePercent;
            DateTimeOffset? lastKnownCaseAt = casePct.HasValue ? now : _current.LastKnownCaseUpdatedAt;

            _current = isOverEar
                ? new BatteryStatus
                {
                    SinglePercent = left ?? right,
                    IsSingleCharging = leftChg || rightChg,
                    PrecisionStep = 10,
                    Source = BatteryDataSource.BleContinuity,
                    UpdatedAt = now
                }
                : new BatteryStatus
                {
                    LeftPercent = left,
                    RightPercent = right,
                    CasePercent = casePct,
                    IsLeftCharging = leftChg,
                    IsRightCharging = rightChg,
                    IsCaseCharging = caseChg,
                    LastKnownCasePercent = lastKnownCase,
                    LastKnownCaseUpdatedAt = lastKnownCaseAt,
                    PrecisionStep = 10,
                    Source = BatteryDataSource.BleContinuity,
                    UpdatedAt = now
                };

            return _current;
        }
    }

    public BatteryStatus ApplyWindowsHfpFallback(int percent, bool isOverEar, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_current.Source is BatteryDataSource.Aacp or BatteryDataSource.BleContinuity &&
                (now - _current.UpdatedAt) < TimeSpan.FromMinutes(2))
            {
                return _current;
            }

            int clamped = Math.Clamp(percent, 0, 100);
            _current = isOverEar
                ? new BatteryStatus
                {
                    SinglePercent = clamped,
                    PrecisionStep = 1,
                    Source = BatteryDataSource.WindowsHfp,
                    UpdatedAt = now
                }
                : new BatteryStatus
                {
                    LeftPercent = clamped,
                    RightPercent = clamped,
                    LastKnownCasePercent = _current.LastKnownCasePercent,
                    LastKnownCaseUpdatedAt = _current.LastKnownCaseUpdatedAt,
                    PrecisionStep = 1,
                    Source = BatteryDataSource.WindowsHfp,
                    UpdatedAt = now
                };

            return _current;
        }
    }

    public bool ShouldFireLowBatteryAlert(int thresholdPercent, bool isOverEar)
    {
        lock (_gate)
        {
            int? min = _current.LowestActivePercent(isOverEar);
            if (!min.HasValue) return false;

            if (min.Value <= thresholdPercent)
            {
                if (_lowBatteryAlertSentForCurrentCycle)
                    return false;
                _lowBatteryAlertSentForCurrentCycle = true;
                return true;
            }

            if (min.Value > thresholdPercent + 10)
            {
                _lowBatteryAlertSentForCurrentCycle = false;
            }

            return false;
        }
    }
}

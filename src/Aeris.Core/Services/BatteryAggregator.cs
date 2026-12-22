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
        DateTimeOffset now,
        bool hasLeft = true, bool hasRight = true, bool hasCase = true, bool hasSingle = true)
    {
        lock (_gate)
        {
            int? mergedLeft = hasLeft ? left : _current.LeftPercent;
            int? mergedRight = hasRight ? right : _current.RightPercent;
            int? mergedCase = hasCase ? casePct : _current.CasePercent;
            int? mergedSingle = hasSingle ? single : _current.SinglePercent;

            bool mergedLeftChg = hasLeft ? leftChg : _current.IsLeftCharging;
            bool mergedRightChg = hasRight ? rightChg : _current.IsRightCharging;
            bool mergedCaseChg = hasCase ? caseChg : _current.IsCaseCharging;
            bool mergedSingleChg = hasSingle ? singleChg : _current.IsSingleCharging;

            int? lastKnownCase = mergedCase ?? _current.LastKnownCasePercent;
            DateTimeOffset? lastKnownCaseAt = mergedCase.HasValue ? now : _current.LastKnownCaseUpdatedAt;

            _current = new BatteryStatus
            {
                LeftPercent = mergedLeft,
                RightPercent = mergedRight,
                CasePercent = mergedCase,
                SinglePercent = mergedSingle,
                IsLeftCharging = mergedLeftChg,
                IsRightCharging = mergedRightChg,
                IsCaseCharging = mergedCaseChg,
                IsSingleCharging = mergedSingleChg,
                LastKnownCasePercent = lastKnownCase,
                LastKnownCaseUpdatedAt = lastKnownCaseAt,
                LeftUpdatedAt = hasLeft ? now : _current.LeftUpdatedAt,
                RightUpdatedAt = hasRight ? now : _current.RightUpdatedAt,
                CaseUpdatedAt = hasCase ? now : _current.CaseUpdatedAt,
                SingleUpdatedAt = hasSingle ? now : _current.SingleUpdatedAt,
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
        DateTimeOffset now,
        bool isAacpChannelLive = false)
    {
        lock (_gate)
        {
            // AirPods push AACP 0x0004 (1% precision) only when charge actually changes (every few minutes).
            // Never downgrade fresh AACP 1%-step readings to coarse 10% BLE nibbles while live & unexpired;
            // once AACP expires (> 10 min without fresh AACP while channel isn't live), allow approximate BLE.
            if (_current.Source == BatteryDataSource.Aacp &&
                (isAacpChannelLive || (now - _current.UpdatedAt) < TimeSpan.FromMinutes(10)))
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
                    SingleUpdatedAt = now,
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
                    LeftUpdatedAt = left.HasValue ? now : _current.LeftUpdatedAt,
                    RightUpdatedAt = right.HasValue ? now : _current.RightUpdatedAt,
                    CaseUpdatedAt = casePct.HasValue ? now : _current.CaseUpdatedAt,
                    PrecisionStep = 10,
                    Source = BatteryDataSource.BleContinuity,
                    UpdatedAt = now
                };

            return _current;
        }
    }

    public BatteryStatus ApplyWindowsHfpFallback(int percent, bool isOverEar, DateTimeOffset now, bool isAacpChannelLive = false)
    {
        lock (_gate)
        {
            // Never overwrite authoritative 1% AACP battery with coarse Windows HFP (10%/20%) steps!
            if (_current.Source == BatteryDataSource.Aacp &&
                (isAacpChannelLive || (now - _current.UpdatedAt) < TimeSpan.FromMinutes(10)))
            {
                return _current;
            }

            if (_current.Source == BatteryDataSource.BleContinuity &&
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

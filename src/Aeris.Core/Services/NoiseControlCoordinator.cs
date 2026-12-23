using Aeris.Core.Models;

namespace Aeris.Core.Services;

public interface IListeningModeTransport
{
    bool IsConnected { get; }
    Task<bool> SendListeningModeAsync(ListeningMode mode, CancellationToken cancellationToken);
}

/// <summary>
/// Manages optimistic listening mode transitions, ordered rapid-switch confirmation queues
/// (aligned with WPods DeviceState.PushListeningMode / ReportListeningMode), physical stem
/// synchronization, previous-mode memory for repeat-hotkey toggling, and timeout rollback.
/// </summary>
public sealed class NoiseControlCoordinator
{
    private readonly object _gate = new();
    private readonly TimeSpan _confirmTimeout;
    private readonly List<(long Id, ListeningMode Mode)> _sentModes = [];
    private IListeningModeTransport? _transport;
    private ListeningMode? _confirmedMode;
    private ListeningMode? _previousConfirmedMode;
    private ListeningMode? _pendingMode;
    private long _activeRequestId;
    private CancellationTokenSource? _timeoutCts;

    public event EventHandler<ListeningModeStateChangedEventArgs>? StateChanged;

    public NoiseControlCoordinator(TimeSpan? confirmTimeout = null)
    {
        _confirmTimeout = confirmTimeout ?? TimeSpan.FromMilliseconds(2500);
    }

    public ListeningMode? ConfirmedMode { get { lock (_gate) return _confirmedMode; } }
    public ListeningMode? PreviousConfirmedMode { get { lock (_gate) return _previousConfirmedMode; } }
    public ListeningMode? PendingMode { get { lock (_gate) return _pendingMode; } }
    public ListeningMode? EffectiveMode { get { lock (_gate) return _pendingMode ?? _confirmedMode; } }

    public void AttachTransport(IListeningModeTransport? transport)
    {
        lock (_gate)
        {
            _transport = transport;
            if (transport is null)
            {
                CancelPendingLocked();
                _sentModes.Clear();
                _pendingMode = null;
            }
        }
    }

    /// <summary>
    /// Applies a hardware report (0x09 0x0D). Clears matching and older in-flight sent modes so
    /// intermediate echoes during rapid switching do not cause flicker, while honoring physical
    /// stem changes cleanly once all pending requests settle or match.
    /// </summary>
    public void ApplyDeviceConfirmation(ListeningMode mode)
    {
        ListeningMode? confirmed;
        ListeningMode? pending;
        bool shouldEmit = true;

        lock (_gate)
        {
            if (_confirmedMode.HasValue && _confirmedMode.Value != mode)
                _previousConfirmedMode = _confirmedMode;
            _confirmedMode = mode;

            if (_sentModes.Count > 0)
            {
                int idx = _sentModes.FindIndex(e => e.Mode == mode);
                if (idx >= 0)
                {
                    _sentModes.RemoveRange(0, idx + 1);
                }

                if (_sentModes.Count > 0)
                {
                    // Newer user request(s) still awaiting echo; keep newest pending visible without flicker!
                    _pendingMode = _sentModes[^1].Mode;
                    shouldEmit = false;
                }
                else
                {
                    CancelPendingLocked();
                    _pendingMode = null;
                }
            }
            else
            {
                CancelPendingLocked();
                _pendingMode = null;
            }

            confirmed = _confirmedMode;
            pending = _pendingMode;
        }

        if (shouldEmit)
        {
            RaiseStateChanged(confirmed, pending, NoiseControlTransitionResult.Confirmed);
        }
    }

    public void ResetState()
    {
        lock (_gate)
        {
            CancelPendingLocked();
            _sentModes.Clear();
            _confirmedMode = null;
            _previousConfirmedMode = null;
            _pendingMode = null;
        }
        RaiseStateChanged(null, null, NoiseControlTransitionResult.Idle);
    }

    public async Task<NoiseControlTransitionResult> RequestModeAsync(ListeningMode requestedMode)
    {
        long requestId;
        IListeningModeTransport? transport;
        CancellationToken token;
        ListeningMode? confirmedSnapshot;

        lock (_gate)
        {
            transport = _transport;
            if (transport is null || !transport.IsConnected)
            {
                return NoiseControlTransitionResult.DriverUnavailable;
            }

            CancelPendingLocked();
            _activeRequestId++;
            requestId = _activeRequestId;
            _sentModes.Add((requestId, requestedMode));
            if (_sentModes.Count > 32)
                _sentModes.RemoveAt(0);
            _pendingMode = requestedMode;
            _timeoutCts = new CancellationTokenSource();
            token = _timeoutCts.Token;
            confirmedSnapshot = _confirmedMode;
        }

        RaiseStateChanged(confirmedSnapshot, requestedMode, NoiseControlTransitionResult.Pending);

        bool sent;
        try
        {
            sent = await transport.SendListeningModeAsync(requestedMode, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return NoiseControlTransitionResult.Superseded;
        }
        catch
        {
            sent = false;
        }

        if (!sent)
        {
            return RollbackIfCurrent(requestId, NoiseControlTransitionResult.Failed);
        }

        try
        {
            await Task.Delay(_confirmTimeout, token).ConfigureAwait(false);
            return RollbackIfCurrent(requestId, NoiseControlTransitionResult.TimedOut);
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                return _activeRequestId == requestId
                    ? NoiseControlTransitionResult.Confirmed
                    : NoiseControlTransitionResult.Superseded;
            }
        }
    }

    private NoiseControlTransitionResult RollbackIfCurrent(long requestId, NoiseControlTransitionResult reason)
    {
        ListeningMode? confirmed;
        lock (_gate)
        {
            int idx = _sentModes.FindIndex(e => e.Id == requestId);
            if (idx >= 0)
                _sentModes.RemoveAt(idx);

            if (_activeRequestId != requestId)
                return NoiseControlTransitionResult.Superseded;

            _sentModes.Clear();
            _pendingMode = null;
            _timeoutCts?.Dispose();
            _timeoutCts = null;
            confirmed = _confirmedMode;
        }

        RaiseStateChanged(confirmed, null, reason);
        return reason;
    }

    private void CancelPendingLocked()
    {
        _timeoutCts?.Cancel();
        _timeoutCts?.Dispose();
        _timeoutCts = null;
    }

    private void RaiseStateChanged(ListeningMode? confirmed, ListeningMode? pending, NoiseControlTransitionResult result)
    {
        StateChanged?.Invoke(this, new ListeningModeStateChangedEventArgs(confirmed, pending, result));
    }
}

public enum NoiseControlTransitionResult
{
    Idle = 0,
    Pending = 1,
    Confirmed = 2,
    Failed = 3,
    TimedOut = 4,
    Superseded = 5,
    DriverUnavailable = 6
}

public sealed class ListeningModeStateChangedEventArgs(
    ListeningMode? confirmedMode,
    ListeningMode? pendingMode,
    NoiseControlTransitionResult result) : EventArgs
{
    public ListeningMode? ConfirmedMode { get; } = confirmedMode;
    public ListeningMode? PendingMode { get; } = pendingMode;
    public ListeningMode? EffectiveMode => PendingMode ?? ConfirmedMode;
    public NoiseControlTransitionResult Result { get; } = result;
}

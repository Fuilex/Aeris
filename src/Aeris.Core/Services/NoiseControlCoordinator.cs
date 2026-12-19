using Aeris.Core.Models;

namespace Aeris.Core.Services;

public interface IListeningModeTransport
{
    bool IsConnected { get; }
    Task<bool> SendListeningModeAsync(ListeningMode mode, CancellationToken cancellationToken);
}

/// <summary>
/// Manages optimistic listening mode transitions, confirmation timeouts, rollbacks,
/// and rapid-click cancellation without corrupting confirmed hardware state.
/// </summary>
public sealed class NoiseControlCoordinator
{
    private readonly object _gate = new();
    private readonly TimeSpan _confirmTimeout;
    private IListeningModeTransport? _transport;
    private ListeningMode? _confirmedMode;
    private ListeningMode? _pendingMode;
    private long _activeRequestId;
    private CancellationTokenSource? _timeoutCts;

    public event EventHandler<ListeningModeStateChangedEventArgs>? StateChanged;

    public NoiseControlCoordinator(TimeSpan? confirmTimeout = null)
    {
        _confirmTimeout = confirmTimeout ?? TimeSpan.FromMilliseconds(2500);
    }

    public ListeningMode? ConfirmedMode { get { lock (_gate) return _confirmedMode; } }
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
            }
        }
    }

    public void ApplyDeviceConfirmation(ListeningMode mode)
    {
        ListeningMode? confirmed;
        lock (_gate)
        {
            CancelPendingLocked();
            _confirmedMode = mode;
            _pendingMode = null;
            confirmed = _confirmedMode;
        }
        RaiseStateChanged(confirmed, null, NoiseControlTransitionResult.Confirmed);
    }

    public void ResetState()
    {
        lock (_gate)
        {
            CancelPendingLocked();
            _confirmedMode = null;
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
            _pendingMode = requestedMode;
            _timeoutCts = new CancellationTokenSource();
            token = _timeoutCts.Token;
            confirmedSnapshot = _confirmedMode;
        }

        // Immediate optimistic UI notification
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

        // Wait for device echo (ApplyDeviceConfirmation cancels token) or timeout rollback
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
            if (_activeRequestId != requestId)
                return NoiseControlTransitionResult.Superseded;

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

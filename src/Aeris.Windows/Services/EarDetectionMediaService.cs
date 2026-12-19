using Aeris.Core.Models;
using Windows.Media.Control;

namespace Aeris.Windows.Services;

/// <summary>
/// Debounced auto-pause / auto-resume handler using WinRT GlobalSystemMediaTransportControls.
/// Only resumes playback if Aeris itself paused it.
/// </summary>
public sealed class EarDetectionMediaService : IDisposable
{
    private readonly TimeSpan _debounce = TimeSpan.FromMilliseconds(600);
    private CancellationTokenSource? _pendingCts;
    private bool _pausedByAeris;
    private bool _lastBothOrOneOut;
    private readonly object _gate = new();

    public bool AutoPauseEnabled { get; set; } = true;
    public bool AutoResumeEnabled { get; set; } = true;

    public void UpdateEarState(EarDetectionState left, EarDetectionState right, bool isOverEar)
    {
        if (left == EarDetectionState.Unknown && right == EarDetectionState.Unknown)
            return;

        bool isWorn = isOverEar
            ? left == EarDetectionState.InEar || right == EarDetectionState.InEar
            : left == EarDetectionState.InEar || right == EarDetectionState.InEar;

        bool shouldPause = !isWorn;

        lock (_gate)
        {
            if (shouldPause == _lastBothOrOneOut)
                return;
            _lastBothOrOneOut = shouldPause;

            _pendingCts?.Cancel();
            _pendingCts?.Dispose();
            _pendingCts = new CancellationTokenSource();
            var ct = _pendingCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(_debounce, ct).ConfigureAwait(false);
                    if (shouldPause && AutoPauseEnabled)
                        await PauseMediaAsync().ConfigureAwait(false);
                    else if (!shouldPause && AutoResumeEnabled)
                        await ResumeMediaIfPausedByAerisAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Superseded by newer ear state
                }
            }, ct);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _pendingCts?.Cancel();
            _pendingCts?.Dispose();
            _pendingCts = null;
            _pausedByAeris = false;
            _lastBothOrOneOut = false;
        }
    }

    private async Task PauseMediaAsync()
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = mgr?.GetCurrentSession();
            if (session is null) return;

            var info = session.GetPlaybackInfo();
            if (info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            {
                bool ok = await session.TryPauseAsync();
                if (ok) _pausedByAeris = true;
            }
        }
        catch
        {
            // Media session API may be unavailable
        }
    }

    private async Task ResumeMediaIfPausedByAerisAsync()
    {
        if (!_pausedByAeris) return;
        _pausedByAeris = false;

        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = mgr?.GetCurrentSession();
            if (session is null) return;

            var info = session.GetPlaybackInfo();
            if (info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
            {
                await session.TryPlayAsync();
            }
        }
        catch
        {
            // Ignore resume failures
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _pendingCts?.Cancel();
            _pendingCts?.Dispose();
            _pendingCts = null;
        }
    }
}

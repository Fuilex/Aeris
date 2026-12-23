using Aeris.Core.Models;
using Aeris.Core.Services;
using Windows.Media.Control;

namespace Aeris.Windows.Services;

/// <summary>
/// Smart debounced auto-pause / auto-resume handler using WinRT GlobalSystemMediaTransportControls.
/// Backed by <see cref="EarDetectionPauseEngine"/>: supports Both / One / Selected bud modes,
/// distinguishes Unknown from removal, uses explicit Pause/Play on the specific GSMTC session
/// paused by Aeris, and never resumes a track manually stopped by the user or hijacks another player.
/// </summary>
public sealed class EarDetectionMediaService : IDisposable
{
    private readonly EarDetectionPauseEngine _engine = new();
    private readonly object _gate = new();
    private CancellationTokenSource? _pendingCts;
    private EarPauseOptions _options = new();
    private Func<bool>? _canActPredicate;
    private bool _disposed;

    public bool AutoPauseEnabled
    {
        get => _options.AutoPauseEnabled;
        set => UpdateOptions(_options with { AutoPauseEnabled = value });
    }

    public bool AutoResumeEnabled
    {
        get => _options.AutoResumeEnabled;
        set => UpdateOptions(_options with { AutoResumeEnabled = value });
    }

    public EarPauseMode Mode
    {
        get => _options.Mode;
        set => UpdateOptions(_options with { Mode = value });
    }

    public void SetCanActPredicate(Func<bool>? predicate) => _canActPredicate = predicate;

    public void UpdateOptions(EarPauseOptions options)
    {
        lock (_gate)
        {
            _options = options;
            _engine.UpdateOptions(options);
        }
    }

    public void UpdateEarState(EarDetectionState left, EarDetectionState right, bool isOverEar)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _engine.UpdateEarState(left, right, isOverEar);

            _pendingCts?.Cancel();
            _pendingCts?.Dispose();
            _pendingCts = null;

            if (!_engine.HasPendingAction)
                return;

            var cts = new CancellationTokenSource();
            _pendingCts = cts;
            int delayMs = Math.Max(20, _options.DebounceMs + 15);
            var ct = cts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                    var decision = _engine.EvaluatePending();
                    if (decision.Action == EarPauseActionKind.Pause)
                    {
                        await PauseMediaAsync().ConfigureAwait(false);
                    }
                    else if (decision.Action == EarPauseActionKind.Resume && !string.IsNullOrWhiteSpace(decision.TargetSessionId))
                    {
                        await ResumeSpecificSessionAsync(decision.TargetSessionId).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Superseded by newer ear state or reset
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
            _engine.Reset();
        }
    }

    public async Task<string?> PauseActiveMediaForConversationAsync()
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = FindPlayingSession(mgr);
            if (session is null) return null;

            bool ok = await session.TryPauseAsync();
            return ok ? session.SourceAppUserModelId : null;
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> ResumeSpecificSessionDirectAsync(string sessionId)
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = FindSessionById(mgr, sessionId);
            if (session is null) return false;

            var info = session.GetPlaybackInfo();
            if (info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
            {
                return await session.TryPlayAsync();
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private async Task PauseMediaAsync()
    {
        if (_canActPredicate is not null && !_canActPredicate())
            return;

        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = FindPlayingSession(mgr);
            if (session is null) return;

            bool ok = await session.TryPauseAsync();
            if (ok && !string.IsNullOrWhiteSpace(session.SourceAppUserModelId))
            {
                _engine.RecordSessionPausedByAeris(session.SourceAppUserModelId);
            }
        }
        catch
        {
            // Media session API may be unavailable
        }
    }

    private async Task ResumeSpecificSessionAsync(string targetSessionId)
    {
        if (_canActPredicate is not null && !_canActPredicate())
            return;

        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (mgr is null) return;

            // If ANY other player started playing meanwhile, never hijack or double-play!
            if (FindPlayingSession(mgr) is not null)
                return;

            var session = FindSessionById(mgr, targetSessionId);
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

    private static GlobalSystemMediaTransportControlsSession? FindPlayingSession(
        GlobalSystemMediaTransportControlsSessionManager? mgr)
    {
        if (mgr is null) return null;
        var current = mgr.GetCurrentSession();
        if (current?.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            return current;

        foreach (var s in mgr.GetSessions())
        {
            if (s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                return s;
        }
        return null;
    }

    private static GlobalSystemMediaTransportControlsSession? FindSessionById(
        GlobalSystemMediaTransportControlsSessionManager? mgr,
        string appUserModelId)
    {
        if (mgr is null) return null;
        foreach (var s in mgr.GetSessions())
        {
            if (string.Equals(s.SourceAppUserModelId, appUserModelId, StringComparison.OrdinalIgnoreCase))
                return s;
        }
        var current = mgr.GetCurrentSession();
        if (current is not null &&
            string.Equals(current.SourceAppUserModelId, appUserModelId, StringComparison.OrdinalIgnoreCase))
            return current;
        return null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _pendingCts?.Cancel();
            _pendingCts?.Dispose();
            _pendingCts = null;
        }
    }
}

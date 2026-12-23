using Aeris.Core.Models;
using Aeris.Core.Services;

namespace Aeris.Windows.Services;

/// <summary>
/// Non-blocking Windows Core Audio host for <see cref="ConversationDuckerEngine"/>.
/// Runs smooth 20 ms ramp ticks only while an episode or quiet timeout is active,
/// distinguishes Aeris conversation writes from manual user volume changes via EventContext GUID,
/// respects active calls/mute, and restores safely on disconnect, endpoint switch, sleep, and exit.
/// </summary>
public sealed class ConversationDuckerService : IDisposable
{
    private const int TickIntervalMs = 20;

    private readonly AudioEndpointService _audioService;
    private readonly Func<bool> _isExternalCallActive;
    private readonly ConversationDuckerEngine _engine;
    private readonly Timer _tickTimer;
    private readonly object _timerGate = new();
    private bool _timerRunning;
    private bool _disposed;

    public event EventHandler<ConversationDuckDiagnostics>? DiagnosticsChanged;
    public event EventHandler? LongSpeechPauseRequested;

    public ConversationDuckDiagnostics Diagnostics => _engine.Diagnostics;
    public ConversationEpisodeState EpisodeState => _engine.State;

    public ConversationDuckerService(AudioEndpointService audioService, Func<bool> isExternalCallActive)
    {
        _audioService = audioService ?? throw new ArgumentNullException(nameof(audioService));
        _isExternalCallActive = isExternalCallActive ?? (() => false);

        var backend = new CoreAudioConversationBackend(_audioService, _isExternalCallActive);
        _engine = new ConversationDuckerEngine(backend);
        _engine.DiagnosticsChanged += (_, d) => DiagnosticsChanged?.Invoke(this, d);
        _engine.LongSpeechPauseRequested += (_, _) => LongSpeechPauseRequested?.Invoke(this, EventArgs.Empty);

        _tickTimer = new Timer(_ => OnTick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void UpdateOptions(ConversationDuckerOptions options)
    {
        if (_disposed) return;
        _engine.UpdateOptions(options);
        SyncTimerState();
    }

    public void Record0x28Sent(bool writeSucceeded)
    {
        if (_disposed) return;
        _engine.Record0x28Sent(writeSucceeded);
    }

    public void OnHardwareConversationAwarenessReported(bool enabled)
    {
        if (_disposed) return;
        _engine.OnHardwareConversationAwarenessReported(enabled);
        SyncTimerState();
    }

    public void BindEndpoint(string? endpointId, string? endpointName, long connectionGeneration, string reason)
    {
        if (_disposed) return;
        _engine.BindEndpoint(endpointId, endpointName, connectionGeneration, reason);
        SyncTimerState();
    }

    public void OnCallStateChanged(bool callActive)
    {
        if (_disposed) return;
        _engine.OnCallStateChanged(callActive);
        SyncTimerState();
    }

    /// <summary>
    /// Enqueues an inbound 0x004B level on the thread pool so the AAP read loop is never blocked by COM calls.
    /// </summary>
    public void PostConversationLevel(byte level, string? endpointId, long connectionGeneration)
    {
        if (_disposed) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (_disposed) return;
            _engine.OnConversationLevel(level, endpointId, connectionGeneration);
            SyncTimerState();
        });
    }

    public void PostExternalVolumeNotification(VolumeNotificationEventArgs e, long connectionGeneration)
    {
        if (_disposed) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (_disposed) return;
            _engine.OnExternalVolumeNotification(
                e.EndpointId,
                connectionGeneration,
                e.Level,
                e.IsMuted,
                e.IsConversationDuckContext);
            SyncTimerState();
        });
    }

    private void OnTick()
    {
        if (_disposed) return;
        _engine.Tick();
        SyncTimerState();
    }

    private void SyncTimerState()
    {
        lock (_timerGate)
        {
            if (_disposed) return;
            bool need = _engine.HasPendingTimerOrRamp;
            if (need && !_timerRunning)
            {
                _timerRunning = true;
                _tickTimer.Change(TickIntervalMs, TickIntervalMs);
            }
            else if (!need && _timerRunning)
            {
                _timerRunning = false;
                _tickTimer.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
    }

    public void OnSystemSuspend()
    {
        if (_disposed) return;
        _engine.OnSuspendOrShutdown("system-suspend");
        SyncTimerState();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_timerGate)
        {
            _timerRunning = false;
            _tickTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        // Synchronously restore bound endpoint if still owned by Aeris before COM objects are torn down
        _engine.OnSuspendOrShutdown("shutdown");
        _tickTimer.Dispose();
    }

    private sealed class CoreAudioConversationBackend(
        AudioEndpointService audioService,
        Func<bool> isExternalCallActive) : IConversationVolumeBackend
    {
        public bool TryGetEndpointVolume(string endpointId, out float level, out bool isMuted) =>
            audioService.TryGetVolumeForEndpoint(endpointId, out level, out isMuted);

        public bool TrySetEndpointVolume(string endpointId, float level01, out string result) =>
            audioService.TrySetVolumeForEndpoint(endpointId, level01, asConversationDuck: true, out result);

        public bool IsCallActive() =>
            isExternalCallActive() || audioService.HasActiveVoiceCaptureSession();
    }
}

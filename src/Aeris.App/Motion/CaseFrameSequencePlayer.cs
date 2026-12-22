using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Aeris.App.Motion;

/// <summary>
/// High-refresh (60-240 Hz) DWM VSync-paced streaming PNG sequence player.
/// - Decodes PNGs off the UI thread across 4 parallel workers into frozen BitmapImage instances (bounded 28-frame sliding window).
/// - Eliminates WPF CompositionTarget.Rendering (~80Hz / 30ms judder) and WriteableBitmap.Lock() stalls by pacing
///   with native hardware DwmFlush() + timeBeginPeriod(1) on a dedicated high-priority VSync loop.
/// - Supports optional GPU sub-frame temporal blending via a paired overlay Image so 60 fps frames glide at full 120-240 Hz.
/// - Immediately stops DwmFlush loop, releases timeBeginPeriod(1), and clears buffers on completion, pause, minimize, or disposal.
/// </summary>
public sealed class CaseFrameSequencePlayer : IDisposable
{
    private const int LookaheadFrames = 28;
    private const int KeepBehindFrames = 2;
    private const int WorkerCount = 4;

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    private readonly ConcurrentDictionary<int, BitmapSource?> _buffer = new();
    private CancellationTokenSource? _runCts;
    private Image? _targetImage;
    private Image? _blendImage;
    private Dispatcher? _dispatcher;
    private string _directory = string.Empty;
    private double _fps = 60.0;
    private int _startFrame;
    private int _endFrame;
    private int _lastBaseFrame = -1;
    private int _lastBlendFrame = -1;
    private volatile int _cursorFrame;
    private long _startTimestamp;
    private double _pausedElapsedSeconds;
    private bool _isPlaying;
    private bool _isPaused;
    private bool _timerPeriodActive;
    private bool _disposed;
    private int _runGeneration;
    private int _uiDispatchPending;

    private Action<int>? _onFrameShown;
    private Action? _onCompleted;

    public bool IsPlaying => _isPlaying && !_isPaused;
    public int CurrentFrameIndex => _lastBaseFrame >= 0 ? _lastBaseFrame : _startFrame;
    public int EndFrameIndex => _endFrame;
    public string ActiveDirectory => _directory;

    public static BitmapSource? TryLoadFrameSync(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public bool ShowStaticFrame(Image target, string directory, int frameIndex, Image? blendImage = null)
    {
        Stop();
        if (_disposed) return false;

        string path = Path.Combine(directory, $"{Math.Max(0, frameIndex):D3}.png");
        var bmp = TryLoadFrameSync(path);
        if (bmp is null)
            return false;

        _directory = directory;
        _startFrame = frameIndex;
        _endFrame = frameIndex;
        _lastBaseFrame = frameIndex;
        _lastBlendFrame = -1;
        _cursorFrame = frameIndex;
        target.Source = bmp;
        if (blendImage is not null)
        {
            blendImage.Opacity = 0.0;
            blendImage.Source = null;
        }
        return true;
    }

    public bool Play(
        Image target,
        string directory,
        int startFrame,
        int endFrame,
        double fps = 60.0,
        bool showFirstFrameImmediately = true,
        Image? blendImage = null,
        Action<int>? onFrameShown = null,
        Action? onCompleted = null)
    {
        Stop();
        if (_disposed || string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return false;

        int safeStart = Math.Max(0, startFrame);
        int safeEnd = Math.Max(safeStart, endFrame);

        _targetImage = target;
        _blendImage = blendImage;
        _dispatcher = target.Dispatcher;
        _directory = directory;
        _startFrame = safeStart;
        _endFrame = safeEnd;
        _fps = Math.Clamp(fps, 1.0, 240.0);
        _onFrameShown = onFrameShown;
        _onCompleted = onCompleted;
        _lastBaseFrame = -1;
        _lastBlendFrame = -1;
        _cursorFrame = safeStart;
        _pausedElapsedSeconds = 0.0;
        _isPaused = false;
        _uiDispatchPending = 0;
        _runGeneration++;
        int gen = _runGeneration;

        if (_blendImage is not null)
        {
            _blendImage.BeginAnimation(System.Windows.UIElement.OpacityProperty, null);
            _blendImage.Opacity = 0.0;
            _blendImage.Source = null;
        }

        if (showFirstFrameImmediately)
        {
            var firstBmp = TryLoadFrameSync(Path.Combine(directory, $"{safeStart:D3}.png"));
            if (firstBmp is null)
                return false;

            target.Source = firstBmp;
            _buffer[safeStart] = firstBmp;
            _lastBaseFrame = safeStart;
            _onFrameShown?.Invoke(safeStart);
        }

        if (safeStart >= safeEnd)
        {
            _isPlaying = false;
            _onCompleted?.Invoke();
            return true;
        }

        _isPlaying = true;
        EnableHighResTimer();

        var cts = new CancellationTokenSource();
        _runCts = cts;
        StartDecoderWorkers(directory, safeStart, safeEnd, gen, cts.Token);
        StartVsyncLoop(safeStart, safeEnd, gen, cts.Token);
        return true;
    }

    public void Pause()
    {
        if (!_isPlaying || _isPaused) return;
        _isPaused = true;
        if (_startTimestamp != 0)
            _pausedElapsedSeconds = Math.Max(0.0, (Stopwatch.GetTimestamp() - _startTimestamp) / (double)Stopwatch.Frequency);
        CancelRunCts();
        DisableHighResTimer();
    }

    public void Resume()
    {
        if (!_isPlaying || !_isPaused || _disposed || _targetImage is null) return;
        _isPaused = false;
        _runGeneration++;
        int gen = _runGeneration;
        EnableHighResTimer();
        var cts = new CancellationTokenSource();
        _runCts = cts;
        StartDecoderWorkers(_directory, _cursorFrame, _endFrame, gen, cts.Token);
        StartVsyncLoop(_startFrame, _endFrame, gen, cts.Token);
    }

    public void Stop()
    {
        _runGeneration++;
        _isPlaying = false;
        _isPaused = false;
        _startTimestamp = 0;
        CancelRunCts();
        DisableHighResTimer();
        _buffer.Clear();

        if (_blendImage is not null && _dispatcher is not null)
        {
            var bi = _blendImage;
            if (_dispatcher.CheckAccess())
            {
                bi.Opacity = 0.0;
                bi.Source = null;
            }
            else
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
                {
                    bi.Opacity = 0.0;
                    bi.Source = null;
                });
            }
        }

        _onFrameShown = null;
        _onCompleted = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _targetImage = null;
        _blendImage = null;
        _dispatcher = null;
    }

    private void CancelRunCts()
    {
        var cts = Interlocked.Exchange(ref _runCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    private void EnableHighResTimer()
    {
        if (_timerPeriodActive) return;
        _timerPeriodActive = true;
        try { timeBeginPeriod(1); } catch { }
    }

    private void DisableHighResTimer()
    {
        if (!_timerPeriodActive) return;
        _timerPeriodActive = false;
        try { timeEndPeriod(1); } catch { }
    }

    private void EvictBehind(int cursor)
    {
        int evictBefore = cursor - KeepBehindFrames;
        foreach (int key in _buffer.Keys)
        {
            if (key < evictBefore)
                _buffer.TryRemove(key, out _);
        }
    }

    private void StartDecoderWorkers(string directory, int startFrame, int endFrame, int generation, CancellationToken ct)
    {
        int sharedNext = startFrame;

        for (int worker = 0; worker < WorkerCount; worker++)
        {
            int workerId = worker;
            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested && generation == _runGeneration)
                {
                    int cursor = _cursorFrame;
                    int maxAhead = Math.Min(endFrame, cursor + LookaheadFrames);

                    int curNext = Volatile.Read(ref sharedNext);
                    if (curNext < cursor)
                        Interlocked.CompareExchange(ref sharedNext, cursor, curNext);

                    int idx = Interlocked.Increment(ref sharedNext);
                    if (idx > maxAhead)
                    {
                        Interlocked.Decrement(ref sharedNext);
                        if (workerId == 0) EvictBehind(cursor);
                        if (Volatile.Read(ref sharedNext) >= endFrame && cursor >= endFrame)
                            return;

                        try { await Task.Delay(2, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return; }
                        continue;
                    }

                    if (idx > endFrame)
                        return;

                    if (!_buffer.ContainsKey(idx))
                    {
                        var bmp = TryLoadFrameSync(Path.Combine(directory, $"{idx:D3}.png"));
                        if (ct.IsCancellationRequested || generation != _runGeneration)
                            return;
                        _buffer[idx] = bmp;
                    }

                    if (workerId == 0 && (idx & 3) == 0)
                        EvictBehind(_cursorFrame);
                }
            }, ct);
        }
    }

    private void StartVsyncLoop(int startFrame, int endFrame, int generation, CancellationToken ct)
    {
        var thread = new Thread(() =>
        {
            // Pre-warm first 8 frames (~10 ms across 4 workers) so frame 1..N never stutter at start
            int warmEnd = Math.Min(endFrame, Math.Max(startFrame, _cursorFrame) + 8);
            long warmLimit = Stopwatch.GetTimestamp() + (long)(0.12 * Stopwatch.Frequency);
            while (!ct.IsCancellationRequested && generation == _runGeneration && Stopwatch.GetTimestamp() < warmLimit)
            {
                bool ready = true;
                for (int k = Math.Max(startFrame + 1, _cursorFrame); k <= warmEnd; k++)
                {
                    if (!_buffer.ContainsKey(k)) { ready = false; break; }
                }
                if (ready) break;
                Thread.Sleep(2);
            }

            if (ct.IsCancellationRequested || generation != _runGeneration)
                return;

            _startTimestamp = Stopwatch.GetTimestamp() - (long)(_pausedElapsedSeconds * Stopwatch.Frequency);
            double totalDuration = (endFrame - startFrame) / _fps;

            while (!ct.IsCancellationRequested && generation == _runGeneration)
            {
                // Hardware DWM VSync wait (165 / 240 Hz native cadence — zero 80Hz WPF jitter!)
                if (DwmFlush() != 0)
                    Thread.Sleep(4);

                if (ct.IsCancellationRequested || generation != _runGeneration)
                    return;

                double elapsed = Math.Max(0.0, (Stopwatch.GetTimestamp() - _startTimestamp) / (double)Stopwatch.Frequency);
                double exactPos = startFrame + elapsed * _fps;
                if (exactPos > endFrame) exactPos = endFrame;

                int f0 = Math.Clamp((int)Math.Floor(exactPos), startFrame, endFrame);
                int f1 = Math.Min(endFrame, f0 + 1);
                double frac = Math.Clamp(exactPos - f0, 0.0, 1.0);
                bool reachedEnd = exactPos >= endFrame && (_lastBaseFrame >= endFrame || elapsed > totalDuration + 0.15);

                _cursorFrame = f0;

                // Coalesce UI updates so Dispatcher queue never builds backlog
                if (Interlocked.CompareExchange(ref _uiDispatchPending, 1, 0) == 0)
                {
                    var disp = _dispatcher;
                    if (disp is null || disp.HasShutdownStarted)
                        return;

                    int capF0 = f0;
                    int capF1 = f1;
                    double capFrac = frac;
                    bool capEnd = reachedEnd;

                    disp.BeginInvoke(DispatcherPriority.Render, () =>
                    {
                        Interlocked.Exchange(ref _uiDispatchPending, 0);
                        if (generation != _runGeneration || !_isPlaying || _isPaused || _targetImage is null)
                            return;

                        ApplyFrameToUi(capF0, capF1, capFrac, capEnd);
                    });
                }

                if (reachedEnd && _lastBaseFrame >= endFrame)
                    return;
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "AerisCaseAnimationVSync"
        };
        thread.Start();
    }

    private void ApplyFrameToUi(int f0, int f1, double frac, bool reachedEnd)
    {
        if (_targetImage is null) return;

        if (f0 != _lastBaseFrame)
        {
            BitmapSource? bmp0 = null;
            int shownIdx = -1;
            if (_buffer.TryGetValue(f0, out var exact0) && exact0 is not null)
            {
                bmp0 = exact0;
                shownIdx = f0;
            }
            else
            {
                for (int probe = f0 - 1; probe > _lastBaseFrame; probe--)
                {
                    if (_buffer.TryGetValue(probe, out var fb) && fb is not null)
                    {
                        bmp0 = fb;
                        shownIdx = probe;
                        break;
                    }
                }
            }

            if (bmp0 is not null && shownIdx > _lastBaseFrame)
            {
                _targetImage.Source = bmp0;
                _lastBaseFrame = shownIdx;
                _onFrameShown?.Invoke(shownIdx);
            }
        }

        // Smooth GPU sub-frame temporal blend between f0 and f1 on 120/165/240 Hz monitors
        if (_blendImage is not null)
        {
            if (reachedEnd || f1 <= _lastBaseFrame || frac <= 0.02 || frac >= 0.98)
            {
                _blendImage.Opacity = 0.0;
            }
            else if (_buffer.TryGetValue(f1, out var bmp1) && bmp1 is not null)
            {
                if (f1 != _lastBlendFrame)
                {
                    _blendImage.Source = bmp1;
                    _lastBlendFrame = f1;
                }
                _blendImage.Opacity = frac;
            }
            else
            {
                _blendImage.Opacity = 0.0;
            }
        }

        if (reachedEnd)
        {
            if (_lastBaseFrame < _endFrame && _buffer.TryGetValue(_endFrame, out var finalBmp) && finalBmp is not null)
            {
                _targetImage.Source = finalBmp;
                _lastBaseFrame = _endFrame;
                _onFrameShown?.Invoke(_endFrame);
            }

            var completed = _onCompleted;
            Stop();
            completed?.Invoke();
        }
    }
}

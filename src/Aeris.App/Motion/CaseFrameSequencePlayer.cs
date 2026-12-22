using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Aeris.App.Motion;

/// <summary>
/// Locked 60 fps streaming PNG sequence player for transparent AirPods case animations.
/// - Decodes PNGs off the UI thread with a bounded sliding window (24 frames ahead, never all 506 frames in RAM).
/// - Uses BitmapCacheOption.OnLoad + Freeze + immediate stream disposal.
/// - Pure monotonic 60.0 fps clock with zero artificial frame-rate slowdown and clean late-frame skipping.
/// - CompositionTarget.Rendering ONLY assigns a ready frozen BitmapSource when the frame index changes.
/// - Immediately unsubscribes CompositionTarget.Rendering and cancels decoding on completion, pause, minimize, or disposal.
/// </summary>
public sealed class CaseFrameSequencePlayer : IDisposable
{
    private const int LookaheadFrames = 24;
    private const int KeepBehindFrames = 2;

    private readonly ConcurrentDictionary<int, BitmapSource?> _buffer = new();
    private CancellationTokenSource? _decodeCts;
    private Image? _targetImage;
    private string _directory = string.Empty;
    private double _fps = 60.0;
    private int _startFrame;
    private int _endFrame;
    private int _lastDisplayedFrame = -1;
    private volatile int _cursorFrame;
    private long _startTimestamp;
    private double _pausedElapsedSeconds;
    private bool _isPlaying;
    private bool _isPaused;
    private bool _renderingHooked;
    private bool _disposed;
    private int _runGeneration;

    private Action<int>? _onFrameShown;
    private Action? _onCompleted;

    public bool IsPlaying => _isPlaying && !_isPaused;
    public int CurrentFrameIndex => _lastDisplayedFrame >= 0 ? _lastDisplayedFrame : _startFrame;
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

    public bool ShowStaticFrame(Image target, string directory, int frameIndex)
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
        _lastDisplayedFrame = frameIndex;
        _cursorFrame = frameIndex;
        target.Source = bmp;
        return true;
    }

    public bool Play(
        Image target,
        string directory,
        int startFrame,
        int endFrame,
        double fps = 60.0,
        bool showFirstFrameImmediately = true,
        Action<int>? onFrameShown = null,
        Action? onCompleted = null)
    {
        Stop();
        if (_disposed || string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return false;

        int safeStart = Math.Max(0, startFrame);
        int safeEnd = Math.Max(safeStart, endFrame);

        _targetImage = target;
        _directory = directory;
        _startFrame = safeStart;
        _endFrame = safeEnd;
        _fps = Math.Clamp(fps, 1.0, 240.0);
        _onFrameShown = onFrameShown;
        _onCompleted = onCompleted;
        _lastDisplayedFrame = -1;
        _cursorFrame = safeStart;
        _pausedElapsedSeconds = 0.0;
        _isPaused = false;
        _runGeneration++;
        int gen = _runGeneration;

        if (showFirstFrameImmediately)
        {
            string firstPath = Path.Combine(directory, $"{safeStart:D3}.png");
            var firstBmp = TryLoadFrameSync(firstPath);
            if (firstBmp is null)
                return false;

            target.Source = firstBmp;
            _lastDisplayedFrame = safeStart;
            _onFrameShown?.Invoke(safeStart);
        }

        if (safeStart >= safeEnd)
        {
            _isPlaying = false;
            _onCompleted?.Invoke();
            return true;
        }

        _isPlaying = true;
        _startTimestamp = Stopwatch.GetTimestamp();

        var cts = new CancellationTokenSource();
        _decodeCts = cts;
        StartDecoderLoop(directory, safeStart, safeEnd, gen, cts.Token);
        HookRendering();
        return true;
    }

    public void Pause()
    {
        if (!_isPlaying || _isPaused) return;
        _isPaused = true;
        _pausedElapsedSeconds = GetElapsedSeconds();
        UnhookRendering();
    }

    public void Resume()
    {
        if (!_isPlaying || !_isPaused || _disposed) return;
        _isPaused = false;
        _startTimestamp = Stopwatch.GetTimestamp() - (long)(_pausedElapsedSeconds * Stopwatch.Frequency);
        HookRendering();
    }

    public void Stop()
    {
        _runGeneration++;
        _isPlaying = false;
        _isPaused = false;
        UnhookRendering();

        var cts = Interlocked.Exchange(ref _decodeCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        _buffer.Clear();
        _onFrameShown = null;
        _onCompleted = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _targetImage = null;
    }

    private double GetElapsedSeconds()
    {
        long now = Stopwatch.GetTimestamp();
        return Math.Max(0.0, (now - _startTimestamp) / (double)Stopwatch.Frequency);
    }

    private void HookRendering()
    {
        if (_renderingHooked) return;
        _renderingHooked = true;
        CompositionTarget.Rendering += OnCompositionRendering;
    }

    private void UnhookRendering()
    {
        if (!_renderingHooked) return;
        _renderingHooked = false;
        CompositionTarget.Rendering -= OnCompositionRendering;
    }

    private void StartDecoderLoop(string directory, int startFrame, int endFrame, int generation, CancellationToken ct)
    {
        // Two lightweight parallel workers ensure 60fps decode stays well ahead even during app cold start
        int sharedNext = startFrame;

        for (int worker = 0; worker < 2; worker++)
        {
            int workerId = worker;
            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested && generation == _runGeneration)
                {
                    int cursor = _cursorFrame;
                    int maxAhead = Math.Min(endFrame, cursor + LookaheadFrames);

                    // Advance sharedNext if playback skipped past it
                    int curNext = Volatile.Read(ref sharedNext);
                    if (curNext < cursor)
                        Interlocked.CompareExchange(ref sharedNext, cursor, curNext);

                    int idx = Interlocked.Increment(ref sharedNext);
                    if (idx > maxAhead)
                    {
                        Interlocked.Decrement(ref sharedNext);

                        if (workerId == 0)
                        {
                            int evictBefore = cursor - KeepBehindFrames;
                            foreach (int key in _buffer.Keys)
                            {
                                if (key < evictBefore)
                                    _buffer.TryRemove(key, out _);
                            }
                        }

                        if (Volatile.Read(ref sharedNext) >= endFrame && cursor >= endFrame)
                            return;

                        try { await Task.Delay(4, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return; }
                        continue;
                    }

                    if (idx > endFrame)
                        return;

                    if (!_buffer.ContainsKey(idx))
                    {
                        string path = Path.Combine(directory, $"{idx:D3}.png");
                        BitmapSource? bmp = TryLoadFrameSync(path);
                        if (ct.IsCancellationRequested || generation != _runGeneration)
                            return;

                        _buffer[idx] = bmp;
                    }

                    if (workerId == 0 && (idx & 3) == 0)
                    {
                        int evictBefore = _cursorFrame - KeepBehindFrames;
                        foreach (int key in _buffer.Keys)
                        {
                            if (key < evictBefore)
                                _buffer.TryRemove(key, out _);
                        }
                    }
                }
            }, ct);
        }
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (!_isPlaying || _isPaused || _targetImage is null)
        {
            UnhookRendering();
            return;
        }

        double elapsed = GetElapsedSeconds();
        double totalDuration = (_endFrame - _startFrame) / _fps;
        int desired = Math.Clamp(_startFrame + (int)Math.Floor(elapsed * _fps), _startFrame, _endFrame);
        _cursorFrame = desired;

        if (desired != _lastDisplayedFrame)
        {
            int bestReady = -1;
            BitmapSource? readyBmp = null;

            if (_buffer.TryGetValue(desired, out var exact))
            {
                if (exact is not null)
                {
                    bestReady = desired;
                    readyBmp = exact;
                }
                else
                {
                    _lastDisplayedFrame = desired;
                    _onFrameShown?.Invoke(desired);
                }
            }
            else
            {
                for (int probe = desired - 1; probe > _lastDisplayedFrame; probe--)
                {
                    if (_buffer.TryGetValue(probe, out var bmp) && bmp is not null)
                    {
                        bestReady = probe;
                        readyBmp = bmp;
                        break;
                    }
                }
            }

            if (readyBmp is not null && bestReady > _lastDisplayedFrame)
            {
                _targetImage.Source = readyBmp;
                _lastDisplayedFrame = bestReady;
                _onFrameShown?.Invoke(bestReady);
            }
        }

        bool finishedFrameReady = _lastDisplayedFrame >= _endFrame;
        bool finishedGraceElapsed = desired >= _endFrame && elapsed > totalDuration + 0.35;
        if (finishedFrameReady || finishedGraceElapsed)
        {
            if (!finishedFrameReady && _buffer.TryGetValue(_endFrame, out var finalBmp) && finalBmp is not null)
            {
                _targetImage.Source = finalBmp;
                _lastDisplayedFrame = _endFrame;
                _onFrameShown?.Invoke(_endFrame);
            }

            var completed = _onCompleted;
            Stop();
            completed?.Invoke();
        }
    }
}

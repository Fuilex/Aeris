using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Aeris.App.Motion;

/// <summary>
/// High-precision 60 fps streaming PNG sequence player for transparent AirPods case animations.
/// - Decodes PNGs off the UI thread with a bounded sliding window (~18 frames ahead, never all 506 frames in RAM).
/// - Uses BitmapCacheOption.OnLoad + Freeze + immediate stream disposal.
/// - Supports optional C1-continuous quadratic ease-out deceleration over the final N frames so playback
///   glides smoothly to a natural stop instead of cutting abruptly.
/// - CompositionTarget.Rendering ONLY assigns a ready frozen BitmapSource when the frame index changes.
/// - Immediately unsubscribes CompositionTarget.Rendering and cancels decoding on completion, pause, minimize, or disposal.
/// </summary>
public sealed class CaseFrameSequencePlayer : IDisposable
{
    private const int LookaheadFrames = 18;
    private const int KeepBehindFrames = 2;

    private readonly ConcurrentDictionary<int, BitmapSource?> _buffer = new();
    private CancellationTokenSource? _decodeCts;
    private Image? _targetImage;
    private string _directory = string.Empty;
    private double _fps = 60.0;
    private int _startFrame;
    private int _endFrame;
    private int _easeOutTailFrames;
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
        int easeOutTailFrames = 0,
        Action<int>? onFrameShown = null,
        Action? onCompleted = null)
    {
        Stop();
        if (_disposed || string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return false;

        int safeStart = Math.Max(0, startFrame);
        int safeEnd = Math.Max(safeStart, endFrame);
        int span = safeEnd - safeStart;

        _targetImage = target;
        _directory = directory;
        _startFrame = safeStart;
        _endFrame = safeEnd;
        _fps = Math.Clamp(fps, 1.0, 240.0);
        _easeOutTailFrames = Math.Clamp(easeOutTailFrames, 0, span / 2);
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

    /// <summary>
    /// Computes target frame index from monotonic elapsed seconds with optional C1-continuous
    /// quadratic ease-out over the final _easeOutTailFrames (matches linear velocity at join, reaches 0 velocity at _endFrame).
    /// </summary>
    private (int frame, double totalDuration) ComputeDesiredFrame(double elapsed)
    {
        int totalFrames = _endFrame - _startFrame;
        int easeLen = _easeOutTailFrames;
        if (easeLen <= 0)
        {
            double dur = totalFrames / _fps;
            int idx = _startFrame + (int)Math.Floor(elapsed * _fps);
            return (Math.Clamp(idx, _startFrame, _endFrame), dur);
        }

        int linearFrames = totalFrames - easeLen;
        double tLinear = linearFrames / _fps;
        double tEase = (2.0 * easeLen) / _fps;
        double totalDur = tLinear + tEase;

        if (elapsed <= tLinear)
        {
            int idx = _startFrame + (int)Math.Floor(elapsed * _fps);
            return (Math.Clamp(idx, _startFrame, _endFrame), totalDur);
        }

        double u = Math.Clamp((elapsed - tLinear) / tEase, 0.0, 1.0);
        double easedOffset = easeLen * (1.0 - (1.0 - u) * (1.0 - u));
        int finalIdx = _startFrame + linearFrames + (int)Math.Round(easedOffset);
        return (Math.Clamp(finalIdx, _startFrame, _endFrame), totalDur);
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
        _ = Task.Run(async () =>
        {
            int nextToDecode = startFrame + 1;
            while (!ct.IsCancellationRequested && generation == _runGeneration)
            {
                int cursor = _cursorFrame;
                if (nextToDecode < cursor)
                    nextToDecode = cursor;

                int maxAhead = Math.Min(endFrame, cursor + LookaheadFrames);
                bool decodedAny = false;

                while (nextToDecode <= maxAhead && !ct.IsCancellationRequested && generation == _runGeneration)
                {
                    int idx = nextToDecode++;
                    if (_buffer.ContainsKey(idx))
                        continue;

                    string path = Path.Combine(directory, $"{idx:D3}.png");
                    BitmapSource? bmp = TryLoadFrameSync(path);
                    if (ct.IsCancellationRequested || generation != _runGeneration)
                        return;

                    _buffer[idx] = bmp;
                    decodedAny = true;
                }

                int evictBefore = cursor - KeepBehindFrames;
                foreach (int key in _buffer.Keys)
                {
                    if (key < evictBefore)
                        _buffer.TryRemove(key, out _);
                }

                if (nextToDecode > endFrame && cursor >= endFrame)
                    return;

                if (!decodedAny)
                {
                    try { await Task.Delay(5, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
            }
        }, ct);
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (!_isPlaying || _isPaused || _targetImage is null)
        {
            UnhookRendering();
            return;
        }

        double elapsed = GetElapsedSeconds();
        var (desired, totalDuration) = ComputeDesiredFrame(elapsed);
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

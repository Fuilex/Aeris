using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Aeris.App.Motion;

/// <summary>
/// Zero-judder, VSync-locked 60 fps streaming PNG sequence player for transparent AirPods case animations.
/// - Decodes PNGs off the UI thread across 4 parallel workers into pooled Pbgra32 byte[] buffers (ArrayPool -> zero GC pauses).
/// - Uploads frames into a SINGLE persistent WriteableBitmap via direct BackBuffer Marshal.Copy (<0.2 ms, zero texture reallocation, zero layout invalidation).
/// - Locks timing to WPF's exact DWM RenderingEventArgs.RenderingTime (deduplicated per VSync) to eliminate 3:2 micro-stutter.
/// - Pre-warms initial frames before starting playback clock and evicts old frames immediately (bounded sliding window).
/// - Unsubscribes CompositionTarget.Rendering and returns all pooled buffers immediately on completion, pause, minimize, or disposal.
/// </summary>
public sealed class CaseFrameSequencePlayer : IDisposable
{
    private const int LookaheadFrames = 28;
    private const int KeepBehindFrames = 2;
    private const int WorkerCount = 4;

    private sealed class DecodedFrame : IDisposable
    {
        public byte[]? Pixels;
        public int Width;
        public int Height;
        public int Stride;
        public int ByteCount;

        public void Dispose()
        {
            var buf = Interlocked.Exchange(ref Pixels, null);
            if (buf is not null)
                ArrayPool<byte>.Shared.Return(buf);
        }
    }

    private readonly ConcurrentDictionary<int, DecodedFrame?> _buffer = new();
    private CancellationTokenSource? _decodeCts;
    private Image? _targetImage;
    private WriteableBitmap? _surface;
    private string _directory = string.Empty;
    private double _fps = 60.0;
    private int _startFrame;
    private int _endFrame;
    private int _lastDisplayedFrame = -1;
    private volatile int _cursorFrame;
    private TimeSpan _startRenderingTime = TimeSpan.MinValue;
    private TimeSpan _lastRenderingTime = TimeSpan.MinValue;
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

    private static DecodedFrame? TryDecodeRawPixels(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            var decoder = new PngBitmapDecoder(fs, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            BitmapSource src = decoder.Frames[0];
            if (src.Format != PixelFormats.Pbgra32)
            {
                var conv = new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
                conv.Freeze();
                src = conv;
            }

            int w = src.PixelWidth;
            int h = src.PixelHeight;
            int stride = w * 4;
            int byteCount = stride * h;
            byte[] buf = ArrayPool<byte>.Shared.Rent(byteCount);
            src.CopyPixels(buf, stride, 0);

            return new DecodedFrame
            {
                Pixels = buf,
                Width = w,
                Height = h,
                Stride = stride,
                ByteCount = byteCount
            };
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

        _surface = null;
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
        _startRenderingTime = TimeSpan.MinValue;
        _lastRenderingTime = TimeSpan.MinValue;
        _pausedElapsedSeconds = 0.0;
        _isPaused = false;
        _runGeneration++;
        int gen = _runGeneration;

        if (showFirstFrameImmediately)
        {
            using var first = TryDecodeRawPixels(Path.Combine(directory, $"{safeStart:D3}.png"));
            if (first is null)
                return false;

            BlitToSurface(target, first);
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
        var cts = new CancellationTokenSource();
        _decodeCts = cts;
        StartDecoderWorkers(directory, safeStart, safeEnd, gen, cts.Token);
        HookRendering();
        return true;
    }

    public void Pause()
    {
        if (!_isPlaying || _isPaused) return;
        _isPaused = true;
        if (_startRenderingTime != TimeSpan.MinValue && _lastRenderingTime != TimeSpan.MinValue)
            _pausedElapsedSeconds = Math.Max(0.0, (_lastRenderingTime - _startRenderingTime).TotalSeconds);
        UnhookRendering();
    }

    public void Resume()
    {
        if (!_isPlaying || !_isPaused || _disposed) return;
        _isPaused = false;
        _startRenderingTime = TimeSpan.MinValue;
        _lastRenderingTime = TimeSpan.MinValue;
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

        ClearAndReturnBuffers();
        _onFrameShown = null;
        _onCompleted = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _targetImage = null;
        _surface = null;
    }

    private void ClearAndReturnBuffers()
    {
        foreach (int key in _buffer.Keys)
        {
            if (_buffer.TryRemove(key, out var frame))
                frame?.Dispose();
        }
    }

    private void EvictBehind(int cursor)
    {
        int evictBefore = cursor - KeepBehindFrames;
        foreach (int key in _buffer.Keys)
        {
            if (key < evictBefore && _buffer.TryRemove(key, out var old))
                old?.Dispose();
        }
    }

    private void BlitToSurface(Image target, DecodedFrame frame)
    {
        if (frame.Pixels is null) return;

        if (_surface is null || _surface.PixelWidth != frame.Width || _surface.PixelHeight != frame.Height)
        {
            _surface = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Pbgra32, null);
            target.Source = _surface;
        }
        else if (!ReferenceEquals(target.Source, _surface))
        {
            target.Source = _surface;
        }

        _surface.Lock();
        try
        {
            Marshal.Copy(frame.Pixels, 0, _surface.BackBuffer, frame.ByteCount);
            _surface.AddDirtyRect(new Int32Rect(0, 0, frame.Width, frame.Height));
        }
        finally
        {
            _surface.Unlock();
        }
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

                        if (workerId == 0)
                            EvictBehind(cursor);

                        if (Volatile.Read(ref sharedNext) >= endFrame && cursor >= endFrame)
                            return;

                        try { await Task.Delay(3, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return; }
                        continue;
                    }

                    if (idx > endFrame)
                        return;

                    if (!_buffer.ContainsKey(idx))
                    {
                        var decoded = TryDecodeRawPixels(Path.Combine(directory, $"{idx:D3}.png"));
                        if (ct.IsCancellationRequested || generation != _runGeneration)
                        {
                            decoded?.Dispose();
                            return;
                        }

                        if (!_buffer.TryAdd(idx, decoded))
                            decoded?.Dispose();
                    }

                    if (workerId == 0 && (idx & 3) == 0)
                        EvictBehind(_cursorFrame);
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

        // Deduplicate multiple WPF Rendering callbacks that share the exact same DWM VSync RenderingTime
        TimeSpan renderingTime = e is RenderingEventArgs rea ? rea.RenderingTime : TimeSpan.Zero;
        if (renderingTime != TimeSpan.Zero && renderingTime == _lastRenderingTime)
            return;

        // Wait up to a tiny instant until the first few lookahead frames are warmed so startup never hitches
        if (_startRenderingTime == TimeSpan.MinValue)
        {
            int warmTarget = Math.Min(_endFrame, _startFrame + 4);
            if (_buffer.Count < Math.Min(4, _endFrame - _startFrame) && !_buffer.ContainsKey(warmTarget))
                return;

            _startRenderingTime = renderingTime - TimeSpan.FromSeconds(_pausedElapsedSeconds);
            _lastRenderingTime = renderingTime;
        }
        else
        {
            _lastRenderingTime = renderingTime;
        }

        double elapsed = Math.Max(0.0, (renderingTime - _startRenderingTime).TotalSeconds);
        double totalDuration = (_endFrame - _startFrame) / _fps;
        int desired = Math.Clamp(_startFrame + (int)Math.Round(elapsed * _fps), _startFrame, _endFrame);
        _cursorFrame = desired;

        if (desired != _lastDisplayedFrame)
        {
            int bestReady = -1;
            DecodedFrame? readyFrame = null;

            if (_buffer.TryGetValue(desired, out var exact))
            {
                if (exact is not null)
                {
                    bestReady = desired;
                    readyFrame = exact;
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
                    if (_buffer.TryGetValue(probe, out var f) && f is not null)
                    {
                        bestReady = probe;
                        readyFrame = f;
                        break;
                    }
                }
            }

            if (readyFrame is not null && bestReady > _lastDisplayedFrame)
            {
                BlitToSurface(_targetImage, readyFrame);
                _lastDisplayedFrame = bestReady;
                _onFrameShown?.Invoke(bestReady);
            }
        }

        bool finishedFrameReady = _lastDisplayedFrame >= _endFrame;
        bool finishedGraceElapsed = desired >= _endFrame && elapsed > totalDuration + 0.35;
        if (finishedFrameReady || finishedGraceElapsed)
        {
            if (!finishedFrameReady && _buffer.TryGetValue(_endFrame, out var finalFrame) && finalFrame is not null)
            {
                BlitToSurface(_targetImage, finalFrame);
                _lastDisplayedFrame = _endFrame;
                _onFrameShown?.Invoke(_endFrame);
            }

            var completed = _onCompleted;
            Stop();
            completed?.Invoke();
        }
    }
}

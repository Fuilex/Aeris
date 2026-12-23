using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Aeris.Setup;

/// <summary>
/// High-refresh (60-240 Hz) DWM VSync-paced offline PNG sequence player for Aeris.Setup Step 0.
/// - Copies embedded uncompressed zip resource into RAM once, then decodes across 4 parallel workers into frozen BitmapImage buffers.
/// - Paced by native hardware DwmFlush() + timeBeginPeriod(1) (eliminates WPF 80Hz jitter and WriteableBitmap.Lock() stalls).
/// - Supports GPU sub-frame temporal blending via an overlay Image for native 165-240 Hz smoothness.
/// </summary>
public sealed class SetupFramePlayer : IDisposable
{
    private const string EmbeddedPreviewZipName = "Aeris.Setup.case_open_preview.zip";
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
    private string? _openDir;
    private byte[]? _zipBytes;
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

    public bool HasFrames { get; private set; }
    public int LastPlayedFrame => _lastBaseFrame;

    public bool TryStartOpenSequence(
        Image target,
        string? explicitFramesDir,
        bool reduceMotion,
        Image? blendImage = null)
    {
        Stop();
        if (_disposed) return false;

        string? openDir = ResolveLocalOpenDirectory(explicitFramesDir);
        bool useEmbeddedZip = openDir is null && HasEmbeddedPreviewZip();

        if (openDir is null && !useEmbeddedZip)
        {
            HasFrames = false;
            return false;
        }

        byte[]? zipBytes = null;
        int frameCount;
        if (openDir is not null)
        {
            frameCount = CountDiskFrames(openDir);
        }
        else
        {
            zipBytes = ReadEmbeddedZipBytes();
            frameCount = zipBytes is not null ? CountZipBytesFrames(zipBytes) : 0;
        }

        if (frameCount <= 0)
        {
            HasFrames = false;
            return false;
        }

        int lastFrame = frameCount - 1;
        int staticFrame = Math.Min(77, lastFrame);

        if (reduceMotion)
        {
            var staticBmp = openDir is not null
                ? TryLoadFromDisk(Path.Combine(openDir, $"{staticFrame:D3}.png"))
                : TryLoadSingleFromZipBytes(zipBytes!, staticFrame);
            if (staticBmp is null)
            {
                HasFrames = false;
                return false;
            }
            target.Source = staticBmp;
            _lastBaseFrame = staticFrame;
            HasFrames = true;
            return true;
        }

        var firstBmp = openDir is not null
            ? TryLoadFromDisk(Path.Combine(openDir, "000.png"))
            : TryLoadSingleFromZipBytes(zipBytes!, 0);
        if (firstBmp is null)
        {
            HasFrames = false;
            return false;
        }

        HasFrames = true;
        _targetImage = target;
        _blendImage = blendImage;
        _dispatcher = target.Dispatcher;
        _openDir = openDir;
        _zipBytes = zipBytes;
        _startFrame = 0;
        _endFrame = lastFrame;
        _fps = 60.0;
        _lastBaseFrame = 0;
        _lastBlendFrame = -1;
        _cursorFrame = 0;
        _pausedElapsedSeconds = 0.0;
        _isPaused = false;
        _uiDispatchPending = 0;
        _runGeneration++;
        int gen = _runGeneration;

        target.Source = firstBmp;
        _buffer[0] = firstBmp;
        if (_blendImage is not null)
        {
            _blendImage.Opacity = 0.0;
            _blendImage.Source = null;
        }

        if (_endFrame <= 0)
            return true;

        _isPlaying = true;
        EnableHighResTimer();
        var cts = new CancellationTokenSource();
        _runCts = cts;

        if (openDir is not null)
            StartDiskWorkers(openDir, 0, _endFrame, gen, cts.Token);
        else
            StartZipWorkers(zipBytes!, 0, _endFrame, gen, cts.Token);

        StartVsyncLoop(0, _endFrame, gen, cts.Token);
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
        if (_openDir is not null)
            StartDiskWorkers(_openDir, _cursorFrame, _endFrame, gen, cts.Token);
        else if (_zipBytes is not null)
            StartZipWorkers(_zipBytes, _cursorFrame, _endFrame, gen, cts.Token);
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
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _targetImage = null;
        _blendImage = null;
        _dispatcher = null;
        _zipBytes = null;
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

    private static bool HasEmbeddedPreviewZip() =>
        Assembly.GetExecutingAssembly().GetManifestResourceInfo(EmbeddedPreviewZipName) is not null;

    private static byte[]? ReadEmbeddedZipBytes()
    {
        try
        {
            using var resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedPreviewZipName);
            if (resStream is null) return null;
            using var ms = new MemoryStream(resStream.CanSeek ? (int)resStream.Length : 1024 * 1024);
            resStream.CopyTo(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    private static string? ResolveLocalOpenDirectory(string? explicitFramesDir)
    {
        var roots = new List<string>(6);
        void Add(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            try { roots.Add(Path.GetFullPath(p.Trim().Trim('"'))); } catch { }
        }

        Add(explicitFramesDir);
        Add(Environment.GetEnvironmentVariable("AERIS_FRAMES_DIR"));
        string localAppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aeris");
        Add(Path.Combine(localAppData, "CustomAssets", "CaseAnimation"));
        Add(Path.Combine(AppContext.BaseDirectory, "Assets", "CaseAnimation"));

        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            string[] candidates =
            [
                Path.Combine(root, "AirPodsPro", "Open"),
                Path.Combine(root, "Frames", "AirPodsPro", "Open"),
                Path.Combine(root, "Frames", "Open"),
                Path.Combine(root, "Open")
            ];
            foreach (string cand in candidates)
            {
                if (File.Exists(Path.Combine(cand, "000.png")))
                    return cand;
            }
        }
        return null;
    }

    private static int CountDiskFrames(string dir)
    {
        if (!File.Exists(Path.Combine(dir, "000.png"))) return 0;
        int lo = 0, hi = 1;
        while (hi < 4096 && File.Exists(Path.Combine(dir, $"{hi:D3}.png"))) { lo = hi; hi *= 2; }
        int left = lo, right = Math.Min(hi, 4095);
        while (left < right)
        {
            int mid = left + (right - left + 1) / 2;
            if (File.Exists(Path.Combine(dir, $"{mid:D3}.png"))) left = mid; else right = mid - 1;
        }
        return left + 1;
    }

    private static int CountZipBytesFrames(byte[] zipBytes)
    {
        try
        {
            using var ms = new MemoryStream(zipBytes, writable: false);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            int count = 0;
            while (zip.GetEntry($"{count:D3}.png") is not null || zip.GetEntry($"Open/{count:D3}.png") is not null)
                count++;
            return count;
        }
        catch { return 0; }
    }

    private static BitmapSource? TryLoadFromDisk(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            return DecodeFrozenBitmap(fs);
        }
        catch { return null; }
    }

    private static BitmapSource? TryLoadSingleFromZipBytes(byte[] zipBytes, int index)
    {
        try
        {
            using var ms = new MemoryStream(zipBytes, writable: false);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            return TryLoadEntryFromZip(zip, index);
        }
        catch { return null; }
    }

    private static BitmapSource? TryLoadEntryFromZip(ZipArchive zip, int index)
    {
        try
        {
            var entry = zip.GetEntry($"{index:D3}.png") ?? zip.GetEntry($"Open/{index:D3}.png");
            if (entry is null) return null;
            using var entryStream = entry.Open();
            using var ms = new MemoryStream((int)Math.Min(entry.Length, 262144));
            entryStream.CopyTo(ms);
            ms.Position = 0;
            return DecodeFrozenBitmap(ms);
        }
        catch { return null; }
    }

    private static BitmapSource DecodeFrozenBitmap(Stream stream)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bmp.StreamSource = stream;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void StartDiskWorkers(string openDir, int startFrame, int endFrame, int generation, CancellationToken ct)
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
                    if (curNext < cursor) Interlocked.CompareExchange(ref sharedNext, cursor, curNext);

                    int idx = Interlocked.Increment(ref sharedNext);
                    if (idx > maxAhead)
                    {
                        Interlocked.Decrement(ref sharedNext);
                        if (workerId == 0) EvictBehind(cursor);
                        if (Volatile.Read(ref sharedNext) >= endFrame && cursor >= endFrame) return;
                        try { await Task.Delay(2, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return; }
                        continue;
                    }
                    if (idx > endFrame) return;

                    if (!_buffer.ContainsKey(idx))
                    {
                        var bmp = TryLoadFromDisk(Path.Combine(openDir, $"{idx:D3}.png"));
                        if (ct.IsCancellationRequested || generation != _runGeneration) return;
                        _buffer[idx] = bmp;
                    }
                    if (workerId == 0 && (idx & 3) == 0) EvictBehind(_cursorFrame);
                }
            }, ct);
        }
    }

    private void StartZipWorkers(byte[] zipBytes, int startFrame, int endFrame, int generation, CancellationToken ct)
    {
        int sharedNext = startFrame;
        for (int worker = 0; worker < WorkerCount; worker++)
        {
            int workerId = worker;
            _ = Task.Run(async () =>
            {
                using var ms = new MemoryStream(zipBytes, writable: false);
                using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

                while (!ct.IsCancellationRequested && generation == _runGeneration)
                {
                    int cursor = _cursorFrame;
                    int maxAhead = Math.Min(endFrame, cursor + LookaheadFrames);

                    int curNext = Volatile.Read(ref sharedNext);
                    if (curNext < cursor) Interlocked.CompareExchange(ref sharedNext, cursor, curNext);

                    int idx = Interlocked.Increment(ref sharedNext);
                    if (idx > maxAhead)
                    {
                        Interlocked.Decrement(ref sharedNext);
                        if (workerId == 0) EvictBehind(cursor);
                        if (Volatile.Read(ref sharedNext) >= endFrame && cursor >= endFrame) return;
                        try { await Task.Delay(2, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return; }
                        continue;
                    }
                    if (idx > endFrame) return;

                    if (!_buffer.ContainsKey(idx))
                    {
                        var bmp = TryLoadEntryFromZip(zip, idx);
                        if (ct.IsCancellationRequested || generation != _runGeneration) return;
                        _buffer[idx] = bmp;
                    }
                    if (workerId == 0 && (idx & 3) == 0) EvictBehind(_cursorFrame);
                }
            }, ct);
        }
    }

    private void StartVsyncLoop(int startFrame, int endFrame, int generation, CancellationToken ct)
    {
        var thread = new Thread(() =>
        {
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
            Name = "AerisSetupAnimationVSync"
        };
        thread.Start();
    }

    private void ApplyFrameToUi(int f0, int f1, double frac, bool reachedEnd)
    {
        if (_targetImage is null) return;

        if (f0 != _lastBaseFrame)
        {
            if (_buffer.TryGetValue(f0, out var exact0) && exact0 is not null)
            {
                _targetImage.Source = exact0;
                _lastBaseFrame = f0;
            }
            else
            {
                for (int probe = f0 - 1; probe > _lastBaseFrame; probe--)
                {
                    if (_buffer.TryGetValue(probe, out var fb) && fb is not null)
                    {
                        _targetImage.Source = fb;
                        _lastBaseFrame = probe;
                        break;
                    }
                }
            }
        }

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
            }
            Stop();
        }
    }
}

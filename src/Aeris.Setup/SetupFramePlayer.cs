using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Aeris.Setup;

/// <summary>
/// Locked 60 fps offline streaming PNG sequence player for Aeris.Setup Step 0.
/// Keeps the embedded zip stream open ONCE inside the background decoder loop (instead of re-opening per frame),
/// decodes off the UI thread with a small bounded sliding window, and stops cleanly on the final frame.
/// </summary>
public sealed class SetupFramePlayer : IDisposable
{
    private const string EmbeddedPreviewZipName = "Aeris.Setup.case_open_preview.zip";
    private const int LookaheadFrames = 24;
    private const int KeepBehindFrames = 2;

    private readonly ConcurrentDictionary<int, BitmapSource?> _buffer = new();
    private CancellationTokenSource? _decodeCts;
    private Image? _targetImage;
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

    public bool HasFrames { get; private set; }
    public int LastPlayedFrame => _lastDisplayedFrame;

    public bool TryStartOpenSequence(
        Image target,
        string? explicitFramesDir,
        bool reduceMotion)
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

        int frameCount = openDir is not null
            ? CountDiskFrames(openDir)
            : CountEmbeddedZipFrames();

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
                : TryLoadSingleFromEmbeddedZip(staticFrame);
            if (staticBmp is null)
            {
                HasFrames = false;
                return false;
            }
            target.Source = staticBmp;
            _lastDisplayedFrame = staticFrame;
            HasFrames = true;
            return true;
        }

        var firstBmp = openDir is not null
            ? TryLoadFromDisk(Path.Combine(openDir, "000.png"))
            : TryLoadSingleFromEmbeddedZip(0);
        if (firstBmp is null)
        {
            HasFrames = false;
            return false;
        }

        HasFrames = true;
        _targetImage = target;
        _startFrame = 0;
        _endFrame = lastFrame;
        _fps = 60.0;
        _lastDisplayedFrame = 0;
        _cursorFrame = 0;
        _pausedElapsedSeconds = 0.0;
        _isPaused = false;
        _runGeneration++;
        int gen = _runGeneration;

        target.Source = firstBmp;

        if (_endFrame <= 0)
            return true;

        _isPlaying = true;
        _startTimestamp = Stopwatch.GetTimestamp();

        var cts = new CancellationTokenSource();
        _decodeCts = cts;
        if (openDir is not null)
            StartDiskDecoderLoop(openDir, _startFrame, _endFrame, gen, cts.Token);
        else
            StartEmbeddedZipDecoderLoop(_startFrame, _endFrame, gen, cts.Token);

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
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _targetImage = null;
    }

    private static bool HasEmbeddedPreviewZip() =>
        Assembly.GetExecutingAssembly().GetManifestResourceInfo(EmbeddedPreviewZipName) is not null;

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
        string localAppData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aeris");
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

    private static int CountEmbeddedZipFrames()
    {
        try
        {
            using var resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedPreviewZipName);
            if (resStream is null) return 0;
            using var zip = new ZipArchive(resStream, ZipArchiveMode.Read);
            int count = 0;
            while (zip.GetEntry($"{count:D3}.png") is not null || zip.GetEntry($"Open/{count:D3}.png") is not null)
                count++;
            return count;
        }
        catch
        {
            return 0;
        }
    }

    private static BitmapSource? TryLoadFromDisk(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            return DecodeFrozenBitmap(fs);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? TryLoadSingleFromEmbeddedZip(int index)
    {
        try
        {
            using var resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedPreviewZipName);
            if (resStream is null) return null;
            using var zip = new ZipArchive(resStream, ZipArchiveMode.Read);
            return TryLoadEntryFromOpenZip(zip, index);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? TryLoadEntryFromOpenZip(ZipArchive zip, int index)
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
        catch
        {
            return null;
        }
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

    private double GetElapsedSeconds() =>
        Math.Max(0.0, (Stopwatch.GetTimestamp() - _startTimestamp) / (double)Stopwatch.Frequency);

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

    private void StartDiskDecoderLoop(string openDir, int startFrame, int endFrame, int generation, CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            int nextToDecode = startFrame + 1;
            while (!ct.IsCancellationRequested && generation == _runGeneration)
            {
                int cursor = _cursorFrame;
                if (nextToDecode < cursor) nextToDecode = cursor;
                int maxAhead = Math.Min(endFrame, cursor + LookaheadFrames);
                bool decodedAny = false;

                while (nextToDecode <= maxAhead && !ct.IsCancellationRequested && generation == _runGeneration)
                {
                    int idx = nextToDecode++;
                    if (_buffer.ContainsKey(idx)) continue;
                    var bmp = TryLoadFromDisk(Path.Combine(openDir, $"{idx:D3}.png"));
                    if (ct.IsCancellationRequested || generation != _runGeneration) return;
                    _buffer[idx] = bmp;
                    decodedAny = true;
                }

                EvictBehind(cursor);
                if (nextToDecode > endFrame && cursor >= endFrame) return;
                if (!decodedAny)
                {
                    try { await Task.Delay(4, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
            }
        }, ct);
    }

    private void StartEmbeddedZipDecoderLoop(int startFrame, int endFrame, int generation, CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            // Open the embedded zip resource ONCE for the entire playback loop (zero repeated zip parsing!)
            using var resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedPreviewZipName);
            if (resStream is null) return;
            using var zip = new ZipArchive(resStream, ZipArchiveMode.Read);

            int nextToDecode = startFrame + 1;
            while (!ct.IsCancellationRequested && generation == _runGeneration)
            {
                int cursor = _cursorFrame;
                if (nextToDecode < cursor) nextToDecode = cursor;
                int maxAhead = Math.Min(endFrame, cursor + LookaheadFrames);
                bool decodedAny = false;

                while (nextToDecode <= maxAhead && !ct.IsCancellationRequested && generation == _runGeneration)
                {
                    int idx = nextToDecode++;
                    if (_buffer.ContainsKey(idx)) continue;
                    var bmp = TryLoadEntryFromOpenZip(zip, idx);
                    if (ct.IsCancellationRequested || generation != _runGeneration) return;
                    _buffer[idx] = bmp;
                    decodedAny = true;
                }

                EvictBehind(cursor);
                if (nextToDecode > endFrame && cursor >= endFrame) return;
                if (!decodedAny)
                {
                    try { await Task.Delay(4, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
            }
        }, ct);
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
            if (_buffer.TryGetValue(desired, out var exact))
            {
                if (exact is not null)
                    _targetImage.Source = exact;
                _lastDisplayedFrame = desired;
            }
            else
            {
                for (int probe = desired - 1; probe > _lastDisplayedFrame; probe--)
                {
                    if (_buffer.TryGetValue(probe, out var bmp) && bmp is not null)
                    {
                        _targetImage.Source = bmp;
                        _lastDisplayedFrame = probe;
                        break;
                    }
                }
            }
        }

        bool finished = _lastDisplayedFrame >= _endFrame ||
                        (desired >= _endFrame && elapsed > totalDuration + 0.35);
        if (finished)
        {
            if (_lastDisplayedFrame < _endFrame && _buffer.TryGetValue(_endFrame, out var finalBmp) && finalBmp is not null)
            {
                _targetImage.Source = finalBmp;
                _lastDisplayedFrame = _endFrame;
            }
            Stop();
        }
    }
}

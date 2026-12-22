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
/// Lightweight offline 60 fps PNG sequence player for Aeris.Setup Step 0 (Open/000..077).
/// Supports local frames directory (--frames-dir / AERIS_FRAMES_DIR / LocalAppData) and an optional
/// embedded preview zip when built with -p:IncludeLocalCaseAnimation=true.
/// Never downloads anything from the network, uses a small sliding decode buffer, and stops rendering on frame 077.
/// </summary>
public sealed class SetupFramePlayer : IDisposable
{
    private const string EmbeddedPreviewZipName = "Aeris.Setup.case_open_preview.zip";
    private const int LookaheadFrames = 10;
    private const int KeepBehindFrames = 2;

    private readonly ConcurrentDictionary<int, BitmapSource?> _buffer = new();
    private CancellationTokenSource? _decodeCts;
    private Image? _targetImage;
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

    public bool HasFrames { get; private set; }

    public bool TryStartOpenSequence(
        Image target,
        string? explicitFramesDir,
        bool reduceMotion,
        int stopFrame = 77)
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

        Func<int, BitmapSource?> loader = openDir is not null
            ? idx => TryLoadFromDisk(Path.Combine(openDir, $"{idx:D3}.png"))
            : idx => TryLoadFromEmbeddedZip(idx);

        if (reduceMotion)
        {
            var staticBmp = loader(stopFrame) ?? loader(0);
            if (staticBmp is null)
            {
                HasFrames = false;
                return false;
            }
            target.Source = staticBmp;
            HasFrames = true;
            return true;
        }

        var firstBmp = loader(0);
        if (firstBmp is null)
        {
            HasFrames = false;
            return false;
        }

        HasFrames = true;
        _targetImage = target;
        _startFrame = 0;
        _endFrame = Math.Max(0, stopFrame);
        _fps = 60.0;
        _easeOutTailFrames = Math.Min(22, _endFrame / 2);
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
        StartDecoderLoop(loader, _startFrame, _endFrame, gen, cts.Token);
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

    private static BitmapSource? TryLoadFromEmbeddedZip(int index)
    {
        try
        {
            using var resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedPreviewZipName);
            if (resStream is null) return null;
            using var zip = new ZipArchive(resStream, ZipArchiveMode.Read);
            var entry = zip.GetEntry($"{index:D3}.png") ?? zip.GetEntry($"Open/{index:D3}.png");
            if (entry is null) return null;
            using var entryStream = entry.Open();
            using var ms = new MemoryStream();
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

    private void StartDecoderLoop(Func<int, BitmapSource?> loader, int startFrame, int endFrame, int generation, CancellationToken ct)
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
                    if (_buffer.ContainsKey(idx)) continue;

                    var bmp = loader(idx);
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
                    try { await Task.Delay(6, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
            }
        }, ct);
    }

    private (int frame, double totalDuration) ComputeDesiredFrame(double elapsed)
    {
        int totalFrames = _endFrame - _startFrame;
        int easeLen = _easeOutTailFrames;
        if (easeLen <= 0)
            return (Math.Clamp(_startFrame + (int)Math.Floor(elapsed * _fps), _startFrame, _endFrame), totalFrames / _fps);

        int linearFrames = totalFrames - easeLen;
        double tLinear = linearFrames / _fps;
        double tEase = (2.0 * easeLen) / _fps;
        double totalDur = tLinear + tEase;
        if (elapsed <= tLinear)
            return (Math.Clamp(_startFrame + (int)Math.Floor(elapsed * _fps), _startFrame, _endFrame), totalDur);

        double u = Math.Clamp((elapsed - tLinear) / tEase, 0.0, 1.0);
        double easedOffset = easeLen * (1.0 - (1.0 - u) * (1.0 - u));
        return (Math.Clamp(_startFrame + linearFrames + (int)Math.Round(easedOffset), _startFrame, _endFrame), totalDur);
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

using System.IO;
using Windows.Graphics.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Aeris.Windows.Services;

public sealed record NowPlayingInfo(
    string Title,
    string Artist,
    bool IsPlaying,
    bool HasActiveSession,
    byte[]? ThumbnailBytes)
{
    public static NowPlayingInfo Empty { get; } = new(string.Empty, string.Empty, false, false, null);
}

/// <summary>
/// Reads active Windows media session metadata (title, artist, album art, playback state)
/// and toggles play/pause so users can audition Custom EQ curves directly inside Aeris.
/// Transcodes any Windows WIC image format (WebP, AVIF, JPEG, PNG, HEIF) to PNG so WPF
/// always renders album art reliably across Chrome, Edge, Spotify, Yandex Music, and Apple Music.
/// </summary>
public static class NowPlayingMediaService
{
    private const int MaxThumbnailBytes = 6 * 1024 * 1024;
    private const uint MaxArtworkEdgePx = 192;

    public static async Task<NowPlayingInfo> GetCurrentAsync()
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (mgr is null)
                return NowPlayingInfo.Empty;

            var session = PickBestSession(mgr);
            if (session is null)
                return NowPlayingInfo.Empty;

            var playback = session.GetPlaybackInfo();
            bool isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            var props = await session.TryGetMediaPropertiesAsync();
            if (props is null || (string.IsNullOrWhiteSpace(props.Title) && string.IsNullOrWhiteSpace(props.Artist)))
                return NowPlayingInfo.Empty;

            byte[]? thumbBytes = null;
            if (props.Thumbnail is not null)
            {
                thumbBytes = await ReadThumbnailAsPngOrRawAsync(props.Thumbnail).ConfigureAwait(false);
            }

            return new NowPlayingInfo(
                props.Title?.Trim() ?? string.Empty,
                props.Artist?.Trim() ?? string.Empty,
                isPlaying,
                true,
                thumbBytes);
        }
        catch
        {
            return NowPlayingInfo.Empty;
        }
    }

    public static async Task<bool> TogglePlayPauseAsync()
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (mgr is null)
                return false;

            var session = PickBestSession(mgr);
            if (session is null)
                return false;

            return await session.TryTogglePlayPauseAsync();
        }
        catch
        {
            return false;
        }
    }

    private static GlobalSystemMediaTransportControlsSession? PickBestSession(
        GlobalSystemMediaTransportControlsSessionManager mgr)
    {
        try
        {
            var sessions = mgr.GetSessions();
            if (sessions is { Count: > 0 })
            {
                // Prefer any actively Playing session first
                foreach (var s in sessions)
                {
                    if (s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        return s;
                }
            }
        }
        catch
        {
            // Fall through to GetCurrentSession
        }

        var current = mgr.GetCurrentSession();
        if (current is not null)
            return current;

        try
        {
            var sessions = mgr.GetSessions();
            if (sessions is { Count: > 0 })
                return sessions[0];
        }
        catch { }

        return null;
    }

    private static async Task<byte[]?> ReadThumbnailAsPngOrRawAsync(IRandomAccessStreamReference thumbRef)
    {
        try
        {
            using var stream = await thumbRef.OpenReadAsync();
            if (stream is null)
                return null;

            // 1. First decode via Windows WIC BitmapDecoder -> clean PNG (handles WebP, AVIF, HEIF, JPEG, PNG, BMP!)
            try
            {
                stream.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(stream);
                uint srcW = decoder.PixelWidth;
                uint srcH = decoder.PixelHeight;
                if (srcW > 0 && srcH > 0)
                {
                    uint dstW = srcW;
                    uint dstH = srcH;
                    if (srcW > MaxArtworkEdgePx || srcH > MaxArtworkEdgePx)
                    {
                        double scale = Math.Min((double)MaxArtworkEdgePx / srcW, (double)MaxArtworkEdgePx / srcH);
                        dstW = Math.Max(1u, (uint)Math.Round(srcW * scale));
                        dstH = Math.Max(1u, (uint)Math.Round(srcH * scale));
                    }

                    var transform = new BitmapTransform
                    {
                        ScaledWidth = dstW,
                        ScaledHeight = dstH,
                        InterpolationMode = BitmapInterpolationMode.Fant
                    };

                    var pixelData = await decoder.GetPixelDataAsync(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Premultiplied,
                        transform,
                        ExifOrientationMode.RespectExifOrientation,
                        ColorManagementMode.DoNotColorManage);

                    byte[] pixels = pixelData.DetachPixelData();
                    using var outStream = new InMemoryRandomAccessStream();
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outStream);
                    encoder.SetPixelData(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Premultiplied,
                        dstW,
                        dstH,
                        96,
                        96,
                        pixels);
                    await encoder.FlushAsync();

                    outStream.Seek(0);
                    using var readStream = outStream.AsStreamForRead();
                    using var ms = new MemoryStream();
                    await readStream.CopyToAsync(ms).ConfigureAwait(false);
                    if (ms.Length > 0)
                        return ms.ToArray();
                }
            }
            catch
            {
                // Fall back to direct raw byte copy below
            }

            // 2. Fallback: read full stream regardless of stream.Size reporting 0 or chunking
            try
            {
                stream.Seek(0);
                using var netStream = stream.AsStreamForRead();
                using var ms = new MemoryStream();
                byte[] chunk = new byte[16384];
                int read;
                while ((read = await netStream.ReadAsync(chunk).ConfigureAwait(false)) > 0)
                {
                    if (ms.Length + read > MaxThumbnailBytes)
                        return null;
                    ms.Write(chunk, 0, read);
                }
                return ms.Length > 0 ? ms.ToArray() : null;
            }
            catch
            {
                return null;
            }
        }
        catch
        {
            return null;
        }
    }
}

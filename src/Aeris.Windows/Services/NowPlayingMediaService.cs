using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Control;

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
/// </summary>
public static class NowPlayingMediaService
{
    public static async Task<NowPlayingInfo> GetCurrentAsync()
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = mgr?.GetCurrentSession();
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
                try
                {
                    using var stream = await props.Thumbnail.OpenReadAsync();
                    if (stream.Size > 0 && stream.Size <= 4 * 1024 * 1024)
                    {
                        byte[] buf = new byte[stream.Size];
                        var readBuf = await stream.ReadAsync(buf.AsBuffer(), (uint)buf.Length, global::Windows.Storage.Streams.InputStreamOptions.None);
                        if (readBuf.Length > 0)
                            thumbBytes = readBuf.ToArray();
                    }
                }
                catch
                {
                    // Thumbnail stream unavailable
                }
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
            var session = mgr?.GetCurrentSession();
            if (session is null)
                return false;

            return await session.TryTogglePlayPauseAsync();
        }
        catch
        {
            return false;
        }
    }
}

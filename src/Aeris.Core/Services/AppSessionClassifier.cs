namespace Aeris.Core.Services;

public sealed record AppAudioSessionGroup(
    string AppId,
    string DisplayName,
    float Volume01,
    bool IsMuted,
    bool IsActive,
    int ProcessCount,
    bool IsMusicApp,
    bool IsCommunicationApp);

/// <summary>
/// Classifies and filters Core Audio application sessions for targeted Conversation Awareness
/// ducking (A02) and independent per-app volume control (A03).
/// </summary>
public static class AppSessionClassifier
{
    private static readonly string[] KnownMusicApps =
    [
        "spotify", "applemusic", "itunes", "foobar2000", "aimp", "musicbee",
        "tidal", "yandexmusic", "vlc", "mpv", "potplayer", "wmplayer", "deezer"
    ];

    private static readonly string[] KnownCommApps =
    [
        "discord", "teams", "ms-teams", "zoom", "skype", "slack", "telegram",
        "ts3client", "mumble", "webex", "viber", "whatsapp"
    ];

    public static string NormalizeAppId(string? processNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(processNameOrPath))
            return "unknown";
        string name = Path.GetFileNameWithoutExtension(processNameOrPath.Trim());
        return string.IsNullOrWhiteSpace(name) ? "unknown" : name.ToLowerInvariant();
    }

    public static bool IsMusicApp(string appId) =>
        KnownMusicApps.Any(k => appId.Contains(k, StringComparison.OrdinalIgnoreCase));

    public static bool IsCommunicationApp(string appId) =>
        KnownCommApps.Any(k => appId.Contains(k, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Selects which active sessions should be ducked for a given <see cref="Aeris.Core.Models.ConversationActionMode"/>.
    /// Never falls back to master volume if targeted mode finds zero matching sessions (A02/A03).
    /// </summary>
    public static IReadOnlyList<AppAudioSessionGroup> SelectSessionsForConversationDuck(
        IReadOnlyList<AppAudioSessionGroup> sessions,
        Aeris.Core.Models.ConversationActionMode mode,
        IReadOnlyCollection<string>? targetApps,
        IReadOnlyCollection<string>? excludedApps)
    {
        var excluded = excludedApps ?? [];
        bool IsExcluded(AppAudioSessionGroup s) =>
            excluded.Any(e => !string.IsNullOrWhiteSpace(e) && s.AppId.Contains(e, StringComparison.OrdinalIgnoreCase));

        return mode switch
        {
            Aeris.Core.Models.ConversationActionMode.DuckMusicOnly =>
                sessions.Where(s => s.IsActive && s.IsMusicApp && !s.IsCommunicationApp && !IsExcluded(s)).ToList(),

            Aeris.Core.Models.ConversationActionMode.DuckSelectedApps =>
                targetApps is null || targetApps.Count == 0
                    ? []
                    : sessions.Where(s =>
                        s.IsActive &&
                        !IsExcluded(s) &&
                        targetApps.Any(t => !string.IsNullOrWhiteSpace(t) && s.AppId.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList(),

            _ => []
        };
    }
}

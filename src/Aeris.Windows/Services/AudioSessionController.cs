using System.Diagnostics;
using System.Runtime.InteropServices;
using Aeris.Core.Models;
using Aeris.Core.Services;
using Aeris.Windows.Interop;

namespace Aeris.Windows.Services;

/// <summary>
/// Per-application Core Audio session controller scoped STRICTLY to the connected AirPods render endpoint (A02, A03, A13).
/// Groups multi-process apps (browsers, Electron apps, games) by stable executable identity,
/// handles session recreation & endpoint switching, and NEVER falls back to master volume when a targeted
/// mode (e.g. "Music Only" / "Spotify Only") has zero matching active sessions.
/// </summary>
public sealed class AudioSessionController
{
    private static readonly Guid AerisSessionVolumeContext = new("E42A1B91-62B0-4F9D-922F-0B6A21D7C411");
    private readonly AudioEndpointService _audioService;
    private readonly object _gate = new();

    // Baseline volumes captured before temporary targeted conversation ducking (appId -> baselineVolume)
    private readonly Dictionary<string, (string EndpointId, float BaselineVolume, float LastWrittenVolume)> _duckedSessions =
        new(StringComparer.OrdinalIgnoreCase);

    public AudioSessionController(AudioEndpointService audioService)
    {
        _audioService = audioService ?? throw new ArgumentNullException(nameof(audioService));
    }

    public IReadOnlyList<AppAudioSessionGroup> GetActiveSessions() =>
        _audioService.EnumerateAppSessionGroups();

    public bool SetAppVolume(string appId, float volume01) =>
        _audioService.SetAppSessionVolume(appId, Math.Clamp(volume01, 0f, 1f), AerisSessionVolumeContext);

    public bool SetAppMute(string appId, bool muted) =>
        _audioService.SetAppSessionMute(appId, muted, AerisSessionVolumeContext);

    public bool ResetAppVolume(string appId) => SetAppVolume(appId, 1.0f);

    /// <summary>
    /// Applies targeted session-level conversation ducking (A02: DuckMusicOnly / DuckSelectedApps).
    /// Leaves Discord, Teams, excluded apps, and master volume completely untouched.
    /// </summary>
    public int ApplyTargetedConversationDuck(
        ConversationActionMode mode,
        int duckPercent,
        IReadOnlyCollection<string>? targetApps,
        IReadOnlyCollection<string>? excludedApps)
    {
        if (mode is not (ConversationActionMode.DuckMusicOnly or ConversationActionMode.DuckSelectedApps))
            return 0;

        string? endpointId = _audioService.ActiveEndpointId;
        if (string.IsNullOrWhiteSpace(endpointId)) return 0;

        var all = _audioService.EnumerateAppSessionGroups();
        var targets = AppSessionClassifier.SelectSessionsForConversationDuck(all, mode, targetApps, excludedApps);
        if (targets.Count == 0)
            return 0; // Explicitly NEVER falls back to master volume!

        float factor = Math.Clamp(duckPercent, 10, 90) / 100f;
        int affected = 0;

        lock (_gate)
        {
            foreach (var app in targets)
            {
                if (app.IsMuted) continue;

                float baseline = _duckedSessions.TryGetValue(app.AppId, out var prev) &&
                                 string.Equals(prev.EndpointId, endpointId, StringComparison.OrdinalIgnoreCase)
                    ? prev.BaselineVolume
                    : app.Volume01;

                // If user manually moved the app's slider during ducking, preserve user's level!
                if (_duckedSessions.TryGetValue(app.AppId, out prev) &&
                    string.Equals(prev.EndpointId, endpointId, StringComparison.OrdinalIgnoreCase) &&
                    MathF.Abs(app.Volume01 - prev.LastWrittenVolume) > 0.015f)
                {
                    _duckedSessions.Remove(app.AppId);
                    continue;
                }

                float ducked = Math.Clamp(baseline * factor, 0f, 1f);
                if (_audioService.SetAppSessionVolume(app.AppId, ducked, AerisSessionVolumeContext))
                {
                    _duckedSessions[app.AppId] = (endpointId, baseline, ducked);
                    affected++;
                }
            }
        }
        return affected;
    }

    public int RestoreTargetedConversationDucks()
    {
        string? endpointId = _audioService.ActiveEndpointId;
        var current = string.IsNullOrWhiteSpace(endpointId)
            ? new Dictionary<string, AppAudioSessionGroup>(StringComparer.OrdinalIgnoreCase)
            : _audioService.EnumerateAppSessionGroups().ToDictionary(s => s.AppId, StringComparer.OrdinalIgnoreCase);

        int restored = 0;
        lock (_gate)
        {
            foreach (var (appId, info) in _duckedSessions.ToList())
            {
                if (!string.Equals(info.EndpointId, endpointId, StringComparison.OrdinalIgnoreCase))
                    continue;

                // Only restore if session still exists and user hasn't manually changed its volume!
                if (current.TryGetValue(appId, out var cur) &&
                    !cur.IsMuted &&
                    MathF.Abs(cur.Volume01 - info.LastWrittenVolume) <= 0.015f)
                {
                    if (_audioService.SetAppSessionVolume(appId, info.BaselineVolume, AerisSessionVolumeContext))
                        restored++;
                }
            }
            _duckedSessions.Clear();
        }
        return restored;
    }

    public static string ResolveProcessNameSafe(uint pid)
    {
        if (pid == 0) return "system";
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return AppSessionClassifier.NormalizeAppId(p.ProcessName);
        }
        catch
        {
            return $"pid-{pid}";
        }
    }
}

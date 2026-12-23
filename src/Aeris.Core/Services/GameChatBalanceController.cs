using Aeris.Core.Models;

namespace Aeris.Core.Services;

public enum BalanceGroup
{
    Unassigned = 0,
    Game = 1,
    Chat = 2
}

public sealed record BalanceApplicationPlan(
    string AppId,
    BalanceGroup Group,
    float BaselineVolume01,
    float TargetVolume01);

/// <summary>
/// Game / Chat Balance controller (A13).
/// Attenuates the non-favored group strictly relative to each app's saved baseline (never boosts above baseline),
/// handles newly launched or restarted chat/game apps automatically, and avoids double-ducking during Conversation Awareness.
/// Balance range: -1.0 (full Game, Chat attenuated) .. 0.0 (neutral) .. +1.0 (full Chat, Game attenuated).
/// </summary>
public sealed class GameChatBalanceController
{
    private readonly Dictionary<string, float> _baselines = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _customGameApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _customChatApps = new(StringComparer.OrdinalIgnoreCase);

    public float Balance { get; private set; } // -1..+1
    public bool IsEnabled { get; set; }

    public void SetBalance(float balanceMinus1ToPlus1) =>
        Balance = Math.Clamp(balanceMinus1ToPlus1, -1f, 1f);

    public void AssignAppGroup(string appId, BalanceGroup group)
    {
        string norm = AppSessionClassifier.NormalizeAppId(appId);
        if (string.IsNullOrEmpty(norm)) return;
        _customGameApps.Remove(norm);
        _customChatApps.Remove(norm);
        if (group == BalanceGroup.Game) _customGameApps.Add(norm);
        else if (group == BalanceGroup.Chat) _customChatApps.Add(norm);
    }

    private static readonly string[] KnownGameTokens =
    [
        "cs2", "csgo", "dota2", "valorant", "overwatch", "apex", "fortnite",
        "minecraft", "eldenring", "cyberpunk", "witcher", "gta", "helldivers",
        "destiny", "pubg", "warzone", "bf2042", "wow", "lol", "league", "steam"
    ];

    public BalanceGroup ClassifyApp(string appId)
    {
        string norm = AppSessionClassifier.NormalizeAppId(appId);
        if (string.IsNullOrEmpty(norm)) return BalanceGroup.Unassigned;
        if (_customChatApps.Contains(norm)) return BalanceGroup.Chat;
        if (_customGameApps.Contains(norm)) return BalanceGroup.Game;

        if (AppSessionClassifier.IsCommunicationApp(norm)) return BalanceGroup.Chat;
        if (KnownGameTokens.Any(g => norm.Contains(g, StringComparison.OrdinalIgnoreCase))) return BalanceGroup.Game;
        return BalanceGroup.Unassigned;
    }

    /// <summary>
    /// Computes target per-app session volumes without ever boosting above baseline.
    /// When <paramref name="conversationDuckFactor"/> is &lt; 1, takes the minimum attenuation instead of multiplying
    /// so apps are never double-ducked.
    /// </summary>
    public IReadOnlyList<BalanceApplicationPlan> ComputePlan(
        IReadOnlyList<(string AppId, float CurrentVolume01)> activeApps,
        float conversationDuckFactor = 1.0f)
    {
        var result = new List<BalanceApplicationPlan>();
        float convFactor = Math.Clamp(conversationDuckFactor, 0.05f, 1.0f);

        // Factor for each side: moving balance toward +1 (Chat) attenuates Game; toward -1 (Game) attenuates Chat.
        float gameFactor = !IsEnabled || Balance <= 0f ? 1.0f : Math.Clamp(1.0f - Balance * 0.85f, 0.10f, 1.0f);
        float chatFactor = !IsEnabled || Balance >= 0f ? 1.0f : Math.Clamp(1.0f + Balance * 0.85f, 0.10f, 1.0f);

        foreach (var (rawId, curVol) in activeApps)
        {
            string appId = AppSessionClassifier.NormalizeAppId(rawId);
            var group = ClassifyApp(appId);
            if (group == BalanceGroup.Unassigned) continue;

            if (!_baselines.TryGetValue(appId, out float baseline))
            {
                baseline = Math.Clamp(curVol, 0f, 1f);
                _baselines[appId] = baseline;
            }
            else if (!IsEnabled || MathF.Abs(Balance) < 0.01f)
            {
                // Track user manual baseline changes when neutral
                baseline = Math.Clamp(curVol, 0f, 1f);
                _baselines[appId] = baseline;
            }

            float balanceFactor = group == BalanceGroup.Game ? gameFactor : chatFactor;
            // Non-compounding with conversation duck (A13 + A06): take the stronger attenuation, never multiply.
            float effectiveFactor = group == BalanceGroup.Chat ? balanceFactor : Math.Min(balanceFactor, convFactor);
            float target = Math.Clamp(baseline * effectiveFactor, 0f, baseline); // Never exceeds baseline!

            result.Add(new BalanceApplicationPlan(appId, group, baseline, target));
        }

        return result;
    }

    public IReadOnlyDictionary<string, float> ResetAndGetRestoreBaselines()
    {
        Balance = 0f;
        IsEnabled = false;
        var copy = new Dictionary<string, float>(_baselines, StringComparer.OrdinalIgnoreCase);
        _baselines.Clear();
        return copy;
    }
}

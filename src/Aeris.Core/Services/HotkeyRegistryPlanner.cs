using Aeris.Core.Models;

namespace Aeris.Core.Services;

public enum HotkeyConflictKind
{
    None = 0,
    InvalidGesture = 1,
    ReservedByWindows = 2,
    DuplicateInAeris = 3,
    InUseByAnotherApp = 4
}

public sealed record HotkeyValidationResult(
    HotkeyConflictKind Conflict,
    string NormalizedGesture,
    HotkeyActionKind? ConflictingAction = null);

/// <summary>
/// Validates global shortcuts before registration, detecting Windows-reserved combos
/// and internal Aeris collisions (W09). Never logs typed keyboard text.
/// </summary>
public static class HotkeyRegistryPlanner
{
    private static readonly HashSet<string> WindowsReserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "Ctrl+Alt+Delete",
        "Ctrl+Alt+Del",
        "Win+L",
        "Alt+Tab",
        "Alt+F4",
        "Ctrl+Shift+Esc",
        "Win+D",
        "Win+E",
        "Win+R",
        "Win+Tab"
    };

    public static string NormalizeGesture(string? gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture))
            return string.Empty;

        var parts = gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool ctrl = false, alt = false, shift = false, win = false;
        string? mainKey = null;

        foreach (string raw in parts)
        {
            string u = raw.ToUpperInvariant();
            switch (u)
            {
                case "CTRL":
                case "CONTROL": ctrl = true; break;
                case "ALT": alt = true; break;
                case "SHIFT": shift = true; break;
                case "WIN":
                case "META": win = true; break;
                default: mainKey = raw.Length == 1 ? raw.ToUpperInvariant() : raw; break;
            }
        }

        if (string.IsNullOrWhiteSpace(mainKey))
            return string.Empty;

        var ordered = new List<string>(5);
        if (ctrl) ordered.Add("Ctrl");
        if (alt) ordered.Add("Alt");
        if (shift) ordered.Add("Shift");
        if (win) ordered.Add("Win");
        ordered.Add(mainKey);
        return string.Join("+", ordered);
    }

    public static HotkeyValidationResult ValidateAssignment(
        HotkeyActionKind targetAction,
        string? candidateGesture,
        IReadOnlyDictionary<HotkeyActionKind, string> existingAssignments)
    {
        string normalized = NormalizeGesture(candidateGesture);
        if (string.IsNullOrEmpty(normalized))
            return new HotkeyValidationResult(HotkeyConflictKind.None, string.Empty);

        if (WindowsReserved.Contains(normalized))
            return new HotkeyValidationResult(HotkeyConflictKind.ReservedByWindows, normalized);

        // Allow pairing ConnectLast and DisconnectActive on the same key (toggle behavior per WPods W09)
        foreach (var (action, raw) in existingAssignments)
        {
            if (action == targetAction) continue;
            string existingNorm = NormalizeGesture(raw);
            if (!string.Equals(existingNorm, normalized, StringComparison.OrdinalIgnoreCase))
                continue;

            bool allowedTogglePair =
                (targetAction == HotkeyActionKind.ConnectLast && action == HotkeyActionKind.DisconnectActive) ||
                (targetAction == HotkeyActionKind.DisconnectActive && action == HotkeyActionKind.ConnectLast);

            if (!allowedTogglePair)
                return new HotkeyValidationResult(HotkeyConflictKind.DuplicateInAeris, normalized, action);
        }

        return new HotkeyValidationResult(HotkeyConflictKind.None, normalized);
    }
}

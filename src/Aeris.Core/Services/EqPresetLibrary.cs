using System.Text.Json;
using Aeris.Core.Models;

namespace Aeris.Core.Services;

public sealed record EqPreset
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; init; } = string.Empty;
    public AirPodsModel? ModelScope { get; init; }
    public CustomEqMode Mode { get; init; } = CustomEqMode.Custom;
    public int Low { get; init; } = CustomEqSettings.NeutralValue;   // 0..100 (neutral 50)
    public int Mid { get; init; } = CustomEqSettings.NeutralValue;   // 0..100 (neutral 50)
    public int High { get; init; } = CustomEqSettings.NeutralValue;  // 0..100 (neutral 50)
    public bool IsFavorite { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public CustomEqSettings ToSettings() => new CustomEqSettings(Mode, Low, Mid, High).Clamped();
}

public sealed record EqPresetBundle(int SchemaVersion, List<EqPreset> Presets);

/// <summary>
/// Hardware 3-band EQ preset library (A11) with per-model scoping, CRUD, favorites, undo stack,
/// and 0..100 native AirPods band units (never fake dB).
/// </summary>
public sealed class EqPresetLibrary
{
    public const int CurrentSchemaVersion = 1;
    private readonly List<EqPreset> _presets = [];
    private readonly Stack<CustomEqSettings> _undoStack = new();

    public IReadOnlyList<EqPreset> All => _presets;

    public EqPresetLibrary(IEnumerable<EqPreset>? initial = null)
    {
        if (initial is not null)
            _presets.AddRange(initial.Select(ClampPreset));
    }

    public static List<EqPreset> CreateBuiltInPresets() =>
    [
        new() { Id = "flat", Name = "Flat (50 / 50 / 50)", Low = 50, Mid = 50, High = 50 },
        new() { Id = "warm-bass", Name = "Warm Bass", Low = 68, Mid = 50, High = 46 },
        new() { Id = "vocal-clarity", Name = "Vocal Clarity", Low = 44, Mid = 66, High = 58 },
        new() { Id = "bright-detail", Name = "Bright Detail", Low = 48, Mid = 54, High = 70 },
        new() { Id = "late-night", Name = "Late Night", Low = 42, Mid = 58, High = 44 },
    ];

    public IReadOnlyList<EqPreset> GetForModel(AirPodsModel model) =>
        _presets
            .Where(p => !p.ModelScope.HasValue || p.ModelScope == AirPodsModel.Unknown || p.ModelScope == model)
            .OrderByDescending(p => p.IsFavorite)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public EqPreset SavePreset(string name, CustomEqSettings settings, AirPodsModel? modelScope = null, string? existingId = null)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new ArgumentException("Preset name cannot be empty.", nameof(name));

        var c = settings.Clamped();
        var preset = new EqPreset
        {
            Id = string.IsNullOrWhiteSpace(existingId) ? Guid.NewGuid().ToString("N")[..10] : existingId,
            Name = trimmed,
            ModelScope = modelScope,
            Mode = c.Mode,
            Low = c.Low,
            Mid = c.Mid,
            High = c.High,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        int idx = _presets.FindIndex(p => string.Equals(p.Id, preset.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
            _presets[idx] = preset with { IsFavorite = _presets[idx].IsFavorite };
        else
            _presets.Add(preset);

        return preset;
    }

    public bool RenamePreset(string id, string newName)
    {
        string trimmed = (newName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed)) return false;
        int idx = _presets.FindIndex(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return false;
        _presets[idx] = _presets[idx] with { Name = trimmed, UpdatedAtUtc = DateTimeOffset.UtcNow };
        return true;
    }

    public EqPreset? DuplicatePreset(string id, string? copyName = null)
    {
        var src = _presets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        if (src is null) return null;
        var dup = src with
        {
            Id = Guid.NewGuid().ToString("N")[..10],
            Name = string.IsNullOrWhiteSpace(copyName) ? $"{src.Name} Copy" : copyName.Trim(),
            IsFavorite = false,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        _presets.Add(dup);
        return dup;
    }

    public bool ToggleFavorite(string id)
    {
        int idx = _presets.FindIndex(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return false;
        _presets[idx] = _presets[idx] with { IsFavorite = !_presets[idx].IsFavorite };
        return true;
    }

    public bool DeletePreset(string id) =>
        _presets.RemoveAll(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;

    public void PushUndo(CustomEqSettings before)
    {
        if (_undoStack.Count >= 20)
        {
            var kept = _undoStack.Take(19).Reverse().ToList();
            _undoStack.Clear();
            foreach (var item in kept) _undoStack.Push(item);
        }
        _undoStack.Push(before.Clamped());
    }

    public bool CanUndo => _undoStack.Count > 0;

    public CustomEqSettings? PopUndo() => _undoStack.Count > 0 ? _undoStack.Pop() : null;

    public string SerializeJson() =>
        JsonSerializer.Serialize(new EqPresetBundle(CurrentSchemaVersion, _presets), new JsonSerializerOptions { WriteIndented = true });

    public static EqPresetLibrary DeserializeJson(string json)
    {
        var bundle = JsonSerializer.Deserialize<EqPresetBundle>(json);
        if (bundle is null || bundle.SchemaVersion > CurrentSchemaVersion)
            return new EqPresetLibrary();
        return new EqPresetLibrary(bundle.Presets);
    }

    private static EqPreset ClampPreset(EqPreset p) => p with
    {
        Low = Math.Clamp(p.Low, CustomEqSettings.MinBandValue, CustomEqSettings.MaxBandValue),
        Mid = Math.Clamp(p.Mid, CustomEqSettings.MinBandValue, CustomEqSettings.MaxBandValue),
        High = Math.Clamp(p.High, CustomEqSettings.MinBandValue, CustomEqSettings.MaxBandValue)
    };
}

/// <summary>
/// Rate-limits rapid EQ writes (e.g. slider drag) while guaranteeing the final resting value is always transmitted (A11).
/// </summary>
public sealed class EqRateLimitedDispatcher
{
    private readonly TimeSpan _minInterval;
    private DateTimeOffset _lastSentUtc = DateTimeOffset.MinValue;
    private CustomEqSettings? _pendingFinal;

    public EqRateLimitedDispatcher(TimeSpan? minInterval = null)
    {
        _minInterval = minInterval ?? TimeSpan.FromMilliseconds(90);
    }

    public CustomEqSettings? Submit(CustomEqSettings desired, DateTimeOffset nowUtc)
    {
        var clamped = desired.Clamped();
        if (nowUtc - _lastSentUtc >= _minInterval)
        {
            _lastSentUtc = nowUtc;
            _pendingFinal = null;
            return clamped;
        }
        _pendingFinal = clamped;
        return null;
    }

    public CustomEqSettings? FlushFinal(DateTimeOffset nowUtc)
    {
        if (_pendingFinal is null) return null;
        var toSend = _pendingFinal;
        _pendingFinal = null;
        _lastSentUtc = nowUtc;
        return toSend;
    }
}

/// <summary>
/// Hold-to-Compare A/B controller (A12): while held, sends baseline/Recommended EQ to AirPods;
/// on release, focus loss, mouse leave, or disconnect, guarantees immediate restoration of edited curve without sticking.
/// </summary>
public sealed class EqComparisonController
{
    private CustomEqSettings? _editedCurve;
    private CustomEqSettings? _baselineCurve;

    public bool IsComparing => _editedCurve is not null;

    public CustomEqSettings? BeginHoldCompare(CustomEqSettings currentEdited, CustomEqSettings? baselineOverride = null)
    {
        if (IsComparing) return null;
        _editedCurve = currentEdited.Clamped();
        _baselineCurve = (baselineOverride ?? CustomEqSettings.Default).Clamped();
        return _baselineCurve;
    }

    public CustomEqSettings? EndHoldCompare()
    {
        if (_editedCurve is null) return null;
        var restore = _editedCurve;
        _editedCurve = null;
        _baselineCurve = null;
        return restore;
    }

    public CustomEqSettings? AbortOnInterrupt() => EndHoldCompare();
}

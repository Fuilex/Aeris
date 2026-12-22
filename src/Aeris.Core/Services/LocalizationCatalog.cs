using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aeris.Core.Services;

public sealed record LocalizationValidationReport(
    string LanguageCode,
    IReadOnlyList<string> MissingKeys,
    IReadOnlyList<string> PlaceholderMismatches)
{
    public bool IsValid => MissingKeys.Count == 0 && PlaceholderMismatches.Count == 0;
}

/// <summary>
/// Externalizable JSON localization pack catalog (W10 / W22).
/// Supports adding new languages via locales/{code}.json without recompiling code,
/// with automatic fallback to built-in RU/EN and automated missing-key & placeholder validation.
/// </summary>
public sealed partial class LocalizationCatalog
{
    private readonly Dictionary<string, Dictionary<string, string>> _packs = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\{(\d+)\}", RegexOptions.Compiled)]
    private static partial Regex PlaceholderRegex();

    public IReadOnlyCollection<string> AvailableLanguages => _packs.Keys;

    public void RegisterPack(string languageCode, IReadOnlyDictionary<string, string> entries)
    {
        if (string.IsNullOrWhiteSpace(languageCode)) return;
        string code = languageCode.Trim().ToLowerInvariant();
        _packs[code] = new Dictionary<string, string>(entries, StringComparer.OrdinalIgnoreCase);
    }

    public int LoadFromDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return 0;

        int loaded = 0;
        foreach (string file in Directory.EnumerateFiles(directoryPath, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                string code = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrWhiteSpace(code)) continue;
                string json = File.ReadAllText(file);
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if (dict is not null && dict.Count > 0)
                {
                    RegisterPack(code, dict);
                    loaded++;
                }
            }
            catch
            {
                // Ignore malformed external pack without crashing Aeris
            }
        }
        return loaded;
    }

    public bool TryGetString(string languageCode, string key, out string value)
    {
        if (_packs.TryGetValue(languageCode, out var pack) &&
            pack.TryGetValue(key, out var found) &&
            !string.IsNullOrEmpty(found))
        {
            value = found;
            return true;
        }
        value = string.Empty;
        return false;
    }

    public string Resolve(string languageCode, string key, string fallback)
    {
        if (TryGetString(languageCode, key, out var found))
            return found;
        if (!string.Equals(languageCode, "en", StringComparison.OrdinalIgnoreCase) &&
            TryGetString("en", key, out var enFallback))
            return enFallback;
        return fallback;
    }

    public LocalizationValidationReport ValidatePack(string referenceLanguage, string targetLanguage)
    {
        var missing = new List<string>();
        var mismatches = new List<string>();

        if (!_packs.TryGetValue(referenceLanguage, out var refPack))
            return new LocalizationValidationReport(targetLanguage, ["<missing-reference-pack>"], []);
        if (!_packs.TryGetValue(targetLanguage, out var tgtPack))
            return new LocalizationValidationReport(targetLanguage, refPack.Keys.ToList(), []);

        foreach (var (key, refVal) in refPack)
        {
            if (!tgtPack.TryGetValue(key, out var tgtVal) || string.IsNullOrWhiteSpace(tgtVal))
            {
                missing.Add(key);
                continue;
            }

            var refPh = ExtractPlaceholders(refVal);
            var tgtPh = ExtractPlaceholders(tgtVal);
            if (!refPh.SetEquals(tgtPh))
            {
                mismatches.Add(key);
            }
        }

        return new LocalizationValidationReport(targetLanguage, missing, mismatches);
    }

    private static HashSet<string> ExtractPlaceholders(string text)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in PlaceholderRegex().Matches(text))
            set.Add(m.Value);
        return set;
    }
}

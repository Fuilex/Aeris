using System.Text.Json;
using Aeris.Core.Models;

namespace Aeris.Windows.Services;

public sealed class JsonSettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _settingsPath;
    private readonly object _gate = new();

    public string SettingsPath => _settingsPath;

    public JsonSettingsService(string? customDirectory = null)
    {
        string dir = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aeris");
        _settingsPath = Path.Combine(dir, "settings.json");
    }

    public AppSettings Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_settingsPath))
                    return new AppSettings();

                string json = File.ReadAllText(_settingsPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                return settings ?? new AppSettings();
            }
            catch
            {
                return new AppSettings();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_gate)
        {
            string? dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(settings, JsonOptions);
            string tempPath = _settingsPath + ".tmp";

            File.WriteAllText(tempPath, json);
            if (File.Exists(_settingsPath))
                File.Replace(tempPath, _settingsPath, null);
            else
                File.Move(tempPath, _settingsPath);
        }
    }
}

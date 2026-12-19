using Aeris.Core.Models;

namespace Aeris.Core.Services;

public sealed class DeviceAssetManager
{
    private readonly string _bundledAssetsRoot;
    private readonly string _customAssetsRoot;
    private readonly string _customIconsRoot;

    public DeviceAssetManager(string? bundledAssetsRoot = null, string? localAppDataOverride = null)
    {
        _bundledAssetsRoot = bundledAssetsRoot ?? Path.Combine(AppContext.BaseDirectory, "Assets");
        string localRoot = localAppDataOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aeris");
        _customAssetsRoot = Path.Combine(localRoot, "CustomAssets");
        _customIconsRoot = Path.Combine(localRoot, "CustomIcons");
    }

    public string CustomAssetsDirectory => _customAssetsRoot;
    public string CustomIconsDirectory => _customIconsRoot;

    public string EnsureCustomAssetsDirectory()
    {
        Directory.CreateDirectory(_customAssetsRoot);
        return _customAssetsRoot;
    }

    public string EnsureCustomIconsDirectory()
    {
        Directory.CreateDirectory(_customIconsRoot);
        return _customIconsRoot;
    }

    public string? GetHeroImagePath(AirPodsModel model, AirPodsColor color)
    {
        var info = AirPodsModelCatalog.GetInfo(model);
        string colorKey = AirPodsModelCatalog.GetColorAssetKey(color);

        var candidates = new List<string>(6);

        if (info.IsOverEar)
        {
            candidates.Add(Path.Combine(_customAssetsRoot, info.AssetFolder, $"hero-{colorKey}.png"));
            candidates.Add(Path.Combine(_customAssetsRoot, info.AssetFolder, "hero.png"));
            candidates.Add(Path.Combine(_bundledAssetsRoot, "Devices", info.AssetFolder, $"hero-{colorKey}.png"));

            // Map cross-generation AirPods Max color aliases gracefully
            string? alias = color switch
            {
                AirPodsColor.Midnight => "space-gray",
                AirPodsColor.SpaceGray => "midnight",
                AirPodsColor.Starlight => "silver",
                AirPodsColor.Silver => "starlight",
                AirPodsColor.Blue => "sky-blue",
                AirPodsColor.SkyBlue => "blue",
                AirPodsColor.Purple => "pink",
                AirPodsColor.Orange => "pink",
                _ => null
            };
            if (alias is not null)
                candidates.Add(Path.Combine(_bundledAssetsRoot, "Devices", info.AssetFolder, $"hero-{alias}.png"));

            candidates.Add(Path.Combine(_bundledAssetsRoot, "Devices", info.AssetFolder, "hero.png"));
        }
        else
        {
            candidates.Add(Path.Combine(_customAssetsRoot, info.AssetFolder, "hero.png"));
            candidates.Add(Path.Combine(_bundledAssetsRoot, "Devices", info.AssetFolder, "hero.png"));
        }

        // Shared silhouette fallback if a specific revision folder shares artwork
        candidates.Add(Path.Combine(_bundledAssetsRoot, "Devices", "AirPodsPro2", "hero.png"));

        return candidates.FirstOrDefault(File.Exists);
    }

    public string? GetComponentImagePath(AirPodsModel model, string componentName, AirPodsColor color = AirPodsColor.White)
    {
        var info = AirPodsModelCatalog.GetInfo(model);
        string fileName = $"{componentName}.png";

        var candidates = new[]
        {
            Path.Combine(_customAssetsRoot, info.AssetFolder, fileName),
            Path.Combine(_bundledAssetsRoot, "Devices", info.AssetFolder, fileName),
            Path.Combine(_bundledAssetsRoot, "Devices", "AirPodsPro2", fileName)
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    public string? GetTrayIconPath(AirPodsModel model, bool isConnected)
    {
        if (!isConnected)
        {
            string disc = Path.Combine(_bundledAssetsRoot, "Tray", "tray-disconnected.ico");
            if (File.Exists(disc)) return disc;
        }

        var info = AirPodsModelCatalog.GetInfo(model);
        string category = Path.Combine(_bundledAssetsRoot, "Tray", $"tray-{info.TrayCategory}.ico");
        if (File.Exists(category)) return category;

        string fallback = Path.Combine(_bundledAssetsRoot, "Tray", "tray-pro.ico");
        return File.Exists(fallback) ? fallback : null;
    }

    public string? GetCustomModeIconSvgPath(ListeningMode mode)
    {
        string fileName = mode switch
        {
            ListeningMode.Off => "mode-off.svg",
            ListeningMode.Transparency => "mode-transparency.svg",
            ListeningMode.Adaptive => "mode-adaptive.svg",
            ListeningMode.NoiseCancellation => "mode-anc.svg",
            _ => string.Empty
        };

        if (string.IsNullOrEmpty(fileName)) return null;

        string customPath = Path.Combine(_customIconsRoot, fileName);
        if (File.Exists(customPath)) return customPath;

        return null;
    }

    public string? GetNoiseTexturePath()
    {
        string path = Path.Combine(_bundledAssetsRoot, "Textures", "glass-noise.png");
        return File.Exists(path) ? path : null;
    }

    public string? GetAppIconPngPath()
    {
        string path = Path.Combine(_bundledAssetsRoot, "AppIcon", "Aeris.png");
        return File.Exists(path) ? path : null;
    }
}

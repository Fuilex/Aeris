namespace Aeris.Core.Models;

public sealed record AirPodsModelInfo(
    AirPodsModel Model,
    ushort ProductId,
    string DisplayName,
    string AssetFolder,
    string TrayCategory,
    bool IsProLine,
    bool IsOverEar);

public static class AirPodsModelCatalog
{
    public const ushort AppleVendorId = 0x004C;

    private static readonly IReadOnlyList<AirPodsModelInfo> _all =
    [
        new(AirPodsModel.AirPods1, 0x2002, "AirPods (1st gen)", "AirPods1", "airpods", false, false),
        new(AirPodsModel.AirPods2, 0x200F, "AirPods (2nd gen)", "AirPods2", "airpods", false, false),
        new(AirPodsModel.AirPods3, 0x2013, "AirPods (3rd gen)", "AirPods3", "airpods", false, false),
        new(AirPodsModel.AirPods4, 0x2019, "AirPods 4", "AirPods4", "airpods", false, false),
        new(AirPodsModel.AirPods4Anc, 0x201B, "AirPods 4 ANC", "AirPods4ANC", "airpods", false, false),
        new(AirPodsModel.AirPodsPro1, 0x200E, "AirPods Pro (1st gen)", "AirPodsPro1", "pro", true, false),
        new(AirPodsModel.AirPodsPro2, 0x2014, "AirPods Pro 2 (Lightning)", "AirPodsPro2", "pro", true, false),
        new(AirPodsModel.AirPodsPro2UsbC, 0x2024, "AirPods Pro 2 (USB-C)", "AirPodsPro2", "pro", true, false),
        new(AirPodsModel.AirPodsPro3, 0x2027, "AirPods Pro 3", "AirPodsPro3", "pro", true, false),
        new(AirPodsModel.AirPodsMax, 0x200A, "AirPods Max (Lightning)", "AirPodsMax", "max", false, true),
        new(AirPodsModel.AirPodsMaxUsbC, 0x201F, "AirPods Max (USB-C)", "AirPodsMax", "max", false, true),
        new(AirPodsModel.AirPods5, 0x2030, "AirPods 5", "AirPods4ANC", "airpods", false, false),
        new(AirPodsModel.AirPodsMax2, 0x0000, "AirPods Max 2", "AirPodsMax", "max", false, true),
    ];

    private static readonly Dictionary<ushort, AirPodsModelInfo> _byPid = BuildPidMap(_all);

    private static Dictionary<ushort, AirPodsModelInfo> BuildPidMap(IReadOnlyList<AirPodsModelInfo> all)
    {
        var map = new Dictionary<ushort, AirPodsModelInfo>();
        foreach (var item in all)
        {
            if (item.ProductId != 0)
                map[item.ProductId] = item;
        }
        // Secondary Apple proximity/product ID for AirPods 5 (WPods Models.cs: 0x2030 & 0x2036)
        var ap5 = all.FirstOrDefault(m => m.Model == AirPodsModel.AirPods5);
        if (ap5 is not null)
            map[0x2036] = ap5;
        return map;
    }

    private static readonly Dictionary<AirPodsModel, AirPodsModelInfo> _byModel =
        _all.ToDictionary(x => x.Model);

    public static IReadOnlyList<AirPodsModelInfo> All => _all;

    public static AirPodsModelInfo UnknownInfo { get; } =
        new(AirPodsModel.Unknown, 0x0000, "AirPods", "AirPodsPro2", "pro", true, false);

    public static AirPodsModelInfo GetInfo(AirPodsModel model) =>
        _byModel.TryGetValue(model, out var info) ? info : UnknownInfo;

    private static readonly Dictionary<string, AirPodsModel> _byAppleModelNumber = new(StringComparer.OrdinalIgnoreCase)
    {
        ["A1523"] = AirPodsModel.AirPods1,
        ["A1722"] = AirPodsModel.AirPods1,
        ["A2031"] = AirPodsModel.AirPods2,
        ["A2032"] = AirPodsModel.AirPods2,
        ["A2564"] = AirPodsModel.AirPods3,
        ["A2565"] = AirPodsModel.AirPods3,
        ["A3050"] = AirPodsModel.AirPods4,
        ["A3053"] = AirPodsModel.AirPods4,
        ["A3054"] = AirPodsModel.AirPods4,
        ["A3055"] = AirPodsModel.AirPods4Anc,
        ["A3056"] = AirPodsModel.AirPods4Anc,
        ["A3057"] = AirPodsModel.AirPods4Anc,
        ["A2083"] = AirPodsModel.AirPodsPro1,
        ["A2084"] = AirPodsModel.AirPodsPro1,
        ["A2698"] = AirPodsModel.AirPodsPro2,
        ["A2699"] = AirPodsModel.AirPodsPro2,
        ["A2931"] = AirPodsModel.AirPodsPro2,
        ["A3047"] = AirPodsModel.AirPodsPro2UsbC,
        ["A3048"] = AirPodsModel.AirPodsPro2UsbC,
        ["A3049"] = AirPodsModel.AirPodsPro2UsbC,
        ["A3063"] = AirPodsModel.AirPodsPro3,
        ["A3064"] = AirPodsModel.AirPodsPro3,
        ["A3065"] = AirPodsModel.AirPodsPro3,
        ["A2096"] = AirPodsModel.AirPodsMax,
        ["A3184"] = AirPodsModel.AirPodsMaxUsbC,
        ["A3531"] = AirPodsModel.AirPods5,
        ["A3532"] = AirPodsModel.AirPods5,
        ["A3533"] = AirPodsModel.AirPods5,
        ["A3439"] = AirPodsModel.AirPods5,
        ["A3440"] = AirPodsModel.AirPods5,
        ["A3441"] = AirPodsModel.AirPods5,
        ["A3454"] = AirPodsModel.AirPodsMax2,
    };

    public static bool TryGetByAppleModelNumber(string? modelNumber, out AirPodsModelInfo info)
    {
        if (!string.IsNullOrWhiteSpace(modelNumber) && _byAppleModelNumber.TryGetValue(modelNumber.Trim(), out var model))
        {
            info = GetInfo(model);
            return true;
        }
        info = UnknownInfo;
        return false;
    }

    public static bool TryGetByProductId(ushort productId, out AirPodsModelInfo info)
    {
        if (_byPid.TryGetValue(productId, out var found))
        {
            info = found;
            return true;
        }
        info = UnknownInfo;
        return false;
    }

    public static string GetColorAssetKey(AirPodsColor color) => color switch
    {
        AirPodsColor.SpaceGray => "space-gray",
        AirPodsColor.Silver => "silver",
        AirPodsColor.SkyBlue => "sky-blue",
        AirPodsColor.Green => "green",
        AirPodsColor.Pink => "pink",
        AirPodsColor.Midnight => "midnight",
        AirPodsColor.Starlight => "starlight",
        AirPodsColor.Blue => "blue",
        AirPodsColor.Purple => "purple",
        AirPodsColor.Orange => "orange",
        _ => "white"
    };

    public static string GetColorDisplayName(AirPodsColor color, string lang) => (color, lang) switch
    {
        (AirPodsColor.White, "en") => "White",
        (AirPodsColor.SpaceGray, "en") => "Space Gray",
        (AirPodsColor.Silver, "en") => "Silver",
        (AirPodsColor.SkyBlue, "en") => "Sky Blue",
        (AirPodsColor.Green, "en") => "Green",
        (AirPodsColor.Pink, "en") => "Pink",
        (AirPodsColor.Midnight, "en") => "Midnight",
        (AirPodsColor.Starlight, "en") => "Starlight",
        (AirPodsColor.Blue, "en") => "Blue",
        (AirPodsColor.Purple, "en") => "Purple",
        (AirPodsColor.Orange, "en") => "Orange",
        (AirPodsColor.White, _) => "Белый",
        (AirPodsColor.SpaceGray, _) => "Серый космос",
        (AirPodsColor.Silver, _) => "Серебристый",
        (AirPodsColor.SkyBlue, _) => "Голубое небо",
        (AirPodsColor.Green, _) => "Зелёный",
        (AirPodsColor.Pink, _) => "Розовый",
        (AirPodsColor.Midnight, _) => "Тёмная ночь",
        (AirPodsColor.Starlight, _) => "Сияющая звезда",
        (AirPodsColor.Blue, _) => "Синий",
        (AirPodsColor.Purple, _) => "Фиолетовый",
        (AirPodsColor.Orange, _) => "Оранжевый",
        _ => "White"
    };
}

namespace Aeris.Core.Models;

public sealed record KnownPairSummary
{
    public string BluetoothAddress { get; init; } = string.Empty;
    public Guid ContainerId { get; init; }
    public string FriendlyName { get; init; } = "AirPods";
    public string? CustomAlias { get; init; }
    public AirPodsModel Model { get; init; } = AirPodsModel.Unknown;
    public AirPodsColor Color { get; init; } = AirPodsColor.White;
    public PairConnectionStage Stage { get; init; } = PairConnectionStage.None;
    public bool IsSelected { get; init; }
    public bool IsPinned { get; init; }
    public string? BatterySummary { get; init; }
    public DateTimeOffset? LastSeenUtc { get; init; }

    public bool IsNearby => (Stage & PairConnectionStage.Nearby) != 0;
    public bool IsPaired => (Stage & PairConnectionStage.Paired) != 0;
    public bool IsConnected => (Stage & PairConnectionStage.Connected) != 0;
    public bool IsAudioActive => (Stage & PairConnectionStage.AudioActive) != 0;
    public bool IsControlActive => (Stage & PairConnectionStage.ControlActive) != 0;

    public string DisplayName => string.IsNullOrWhiteSpace(CustomAlias) ? FriendlyName : CustomAlias;
}

public sealed class KnownPairProfile
{
    public string BluetoothAddress { get; set; } = string.Empty;
    public string LastKnownName { get; set; } = "AirPods";
    public AirPodsModel LastKnownModel { get; set; } = AirPodsModel.Unknown;
    public AirPodsColor LastKnownColor { get; set; } = AirPodsColor.White;
    public DateTimeOffset LastConnectedUtc { get; set; }
    public DateTimeOffset LastSeenUtc { get; set; }
    public bool Pinned { get; set; }
}

public sealed record PairingGuideInfo(string ModelGroupTitle, IReadOnlyList<string> Steps, string SwitchNotice);

public static class PairingGuideCatalog
{
    public static PairingGuideInfo GetGuide(AirPodsModel model, bool isEn)
    {
        if (model is AirPodsModel.AirPodsMax or AirPodsModel.AirPodsMaxUsbC)
        {
            return new PairingGuideInfo(
                isEn ? "AirPods Max" : "AirPods Max",
                isEn
                    ? [
                        "Take AirPods Max out of the Smart Case.",
                        "Press and hold the Noise Control button until the status light flashes white.",
                        "Open Windows Bluetooth Settings → Add device → Bluetooth and select your AirPods Max."
                      ]
                    : [
                        "Достаньте AirPods Max из Smart Case.",
                        "Нажмите и удерживайте кнопку управления шумом, пока индикатор не замигает белым.",
                        "Откройте Настройки Bluetooth Windows → Добавить устройство → Bluetooth и выберите AirPods Max."
                      ],
                isEn
                    ? "If your AirPods Max are connected to an iPhone or iPad, connecting here will switch audio to this PC."
                    : "Если AirPods Max подключены к iPhone или iPad, подключение здесь переведёт звук на этот ПК.");
        }

        if (model is AirPodsModel.AirPods4 or AirPodsModel.AirPods4Anc or AirPodsModel.AirPodsPro3)
        {
            return new PairingGuideInfo(
                isEn ? "AirPods 4 / Pro 3 (Capacitive Case)" : "AirPods 4 / Pro 3 (сенсорный кейс)",
                isEn
                    ? [
                        "Open the charging case lid with both AirPods inside.",
                        "Double-tap the front of the charging case below the status light until it flashes white.",
                        "Open Windows Bluetooth Settings → Add device → Bluetooth and select your AirPods."
                      ]
                    : [
                        "Откройте крышку кейса с наушниками внутри.",
                        "Дважды коснитесь передней панели кейса под индикатором, пока он не замигает белым.",
                        "Откройте Настройки Bluetooth Windows → Добавить устройство → Bluetooth и выберите наушники."
                      ],
                isEn
                    ? "If these AirPods are active on your phone, connecting may take over the connection to this PC."
                    : "Если наушники сейчас подключены к телефону, подключение переключит их на этот ПК.");
        }

        return new PairingGuideInfo(
            isEn ? "AirPods / AirPods Pro (Back Button Case)" : "AirPods / AirPods Pro (кейс с кнопкой)",
            isEn
                ? [
                    "Open the charging case lid with your AirPods inside.",
                    "Press and hold the setup button on the back of the case until the status light flashes white.",
                    "Open Windows Bluetooth Settings → Add device → Bluetooth and choose your AirPods."
                  ]
                : [
                    "Откройте крышку зарядного кейса с наушниками внутри.",
                    "Нажмите и удерживайте кнопку на задней стороне кейса, пока индикатор не замигает белым.",
                    "Откройте Настройки Bluetooth Windows → Добавить устройство → Bluetooth и выберите наушники."
                  ],
            isEn
                ? "If these AirPods are connected to your phone, choosing Connect will switch them to this PC."
                : "Если наушники сейчас подключены к телефону, кнопка «Подключить» переключит их на этот ПК.");
    }
}

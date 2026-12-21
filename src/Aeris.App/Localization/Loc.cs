using System.ComponentModel;
using Aeris.Core.Models;

namespace Aeris.App.Localization;

/// <summary>
/// Live Russian (default) / English localization provider.
/// Switching Language updates every bound string immediately without restart.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Current { get; } = new();

    private string _language = "ru";
    public string Language
    {
        get => _language;
        set
        {
            string normalized = value == "en" ? "en" : "ru";
            if (_language == normalized) return;
            _language = normalized;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    public bool IsEn => _language == "en";

    public event PropertyChangedEventHandler? PropertyChanged;

    private string T(string ru, string en) => IsEn ? en : ru;

    // Status
    public string StatusConnected => T("Подключено", "Connected");
    public string StatusDisconnected => T("Не подключено", "Not Connected");
    public string StatusBluetoothOff => T("Bluetooth выключен", "Bluetooth Off");
    public string StatusInEar => T("В ушах", "In Ear");
    public string StatusInCase => T("В кейсе", "In Case");

    // Service state pills (shown only when attention is needed)
    public string PillServiceRestartRequired => T("Перезагрузите ПК для активации управления AirPods", "Restart PC to activate AirPods control");
    public string PillServiceGuardTripped => T("Защитный режим Bluetooth • Нажмите, чтобы повторить", "Bluetooth Safe Mode • Click to retry");
    public string PillServiceStarting => T("Подключение службы управления AirPods…", "Connecting AirPods control service…");
    public string PillServiceUnavailable => T("Служба управления не активна • Открыть диагностику", "Control service inactive • Open diagnostics");
    public string PillServiceUnsupported => T("Адаптер Bluetooth не поддерживается службой", "Bluetooth adapter unsupported by service");

    // Battery
    public string BatteryLeft => T("Левый", "Left");
    public string BatteryRight => T("Правый", "Right");
    public string BatteryCase => T("Кейс", "Case");
    public string BatteryCharge => T("Заряд", "Battery");

    // Modes
    public string ModeOff => T("Выкл.", "Off");
    public string ModeTransparency => T("Прозрачность", "Transparency");
    public string ModeAdaptive => T("Адаптивный", "Adaptive");
    public string ModeNoiseCancellation => T("Шумоподавление", "Noise Cancellation");

    // Actions & Additional Controls
    public string Connect => T("Подключить", "Connect");
    public string BluetoothSettings => T("Настройки Bluetooth", "Bluetooth Settings");
    public string ConversationAwareness => T("Распознавание разговора", "Conversation Awareness");
    public string PersonalizedVolume => T("Персонализированная громкость", "Personalized Volume");
    public string AutoPauseTitle => T("Автопауза при снятии", "Automatic Ear Detection");
    public string AllowOffModeTitle => T("Показывать режим «Выкл.»", "Show Off Listening Mode");
    public string ControlChannelStartingHint => T("Канал управления AirPods ещё подключается…", "AirPods control channel is connecting…");

    // Settings Navigation
    public string SettingsTitle => T("Настройки", "Settings");
    public string Back => T("Назад", "Back");
    public string Done => T("Готово", "Done");

    // Settings Sections
    public string SectionGeneral => T("ОСНОВНЫЕ", "GENERAL");
    public string SectionAppearance => T("ВНЕШНИЙ ВИД", "APPEARANCE");
    public string SectionHeadphones => T("НАУШНИКИ", "HEADPHONES");
    public string SectionNotifications => T("УВЕДОМЛЕНИЯ", "NOTIFICATIONS");
    public string SectionAbout => T("ОБ УСТРОЙСТВЕ", "ABOUT DEVICE");
    public string SectionDeveloper => T("ДЛЯ РАЗРАБОТЧИКОВ", "DEVELOPER DIAGNOSTICS");

    // General Settings
    public string LaunchWithWindows => T("Запускать с Windows", "Launch at Login");
    public string StartMinimized => T("Запускать в трее", "Start Minimized to Tray");
    public string LanguageLabel => T("Язык", "Language");
    public string ThemeLabel => T("Тема", "Appearance");
    public string ThemeSystem => T("Системная", "System");
    public string ThemeLight => T("Светлая", "Light");
    public string ThemeDark => T("Тёмная", "Dark");

    // Style sub-page
    public string StyleTitle => T("Стиль", "Style");
    public string SectionStyleBg => T("ФОН И ЦВЕТ", "BACKGROUND & COLOR");
    public string SectionStyleGlass => T("СТЕКЛО И ДВИЖЕНИЕ", "GLASS & MOTION");
    public string SectionStyleAssets => T("МОДЕЛЬ И ИКОНКИ", "MODEL & ASSETS");

    // Appearance Settings
    public string TransparencyLabel => T("Фон Liquid Glass", "Liquid Glass Backdrop");
    public string GlassLookClear => T("Прозрачный", "Clear");
    public string GlassLookTinted => T("Тонированный", "Tinted");
    public string GlassLookDescription => T(
        "Выберите внешний вид Liquid Glass. «Прозрачный» сильнее пропускает фон под окном. «Тонированный» повышает плотность и контраст.",
        "Choose your preferred look for Liquid Glass. Clear is more transparent, revealing the content beneath. Tinted increases opacity and adds more contrast.");
    public string GlassToneLabel => T("Тон стекла", "Glass Tone");
    public string GlassToneAuto => T("Авто", "Auto");
    public string GlassToneDark => T("Тёмный", "Dark");
    public string GlassToneLight => T("Светлый", "Light");
    public string BlurIntensityLabel => T("Прозрачность эффекта", "Effect Transparency");
    public string AnimatedBackgroundLabel => T("Живой фон", "Animated Aura");
    public string BackgroundStyleLabel => T("Стиль фона", "Background Style");
    public string StylePureGlass => "Liquid Glass";
    public string StyleAuroraBlue => T("Сапфир", "Sapphire");
    public string StyleNorthern => T("Океан", "Ocean");
    public string StyleTwilight => T("Полночь", "Midnight");
    public string StyleEmber => T("Роза", "Rose");
    public string StyleObsidian => T("Обсидиан", "Obsidian");
    public string BackgroundColorLabel => T("Цвет фона", "Background Tint");
    public string AccentColorLabel => T("Акцентный цвет", "Accent Color");

    public string FormatBackgroundStyleName(string? styleKey) => (styleKey ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "pure-glass" => StylePureGlass,
        "aurora-blue" => StyleAuroraBlue,
        "northern" => StyleNorthern,
        "twilight" => StyleTwilight,
        "ember" => StyleEmber,
        "obsidian" => StyleObsidian,
        _ => StyleObsidian
    };
    public string CustomHexLabel => T("Свой цвет (HEX)", "Custom HEX");
    public string ReduceMotionLabel => T("Уменьшение движения", "Reduce Motion");
    public string ConnectionPopupLabel => T("Окно при подключении", "Connection Pop-up");
    public string ModelOverrideLabel => T("Изображение модели", "Device Artwork");
    public string ColorOverrideLabel => T("Цвет модели", "Device Color");
    public string AutoDetect => T("Автоопределение", "Automatic");
    public string OpenCustomAssets => T("Папка своих PNG", "Custom PNG Folder");
    public string OpenCustomIcons => T("Папка своих SVG", "Custom SVG Folder");

    // Headphones Settings
    public string AutoPauseLabel => T("Автопауза при снятии", "Auto-Pause on Remove");
    public string AutoResumeLabel => T("Автовоспроизведение", "Auto-Resume on Insert");
    public string HotkeysLabel => T("Горячая клавиша режима", "Mode Cycle Hotkey");

    // Notifications Settings
    public string NotifyConnect => T("При подключении", "On Connect");
    public string NotifyDisconnect => T("При отключении", "On Disconnect");
    public string NotifyOtherDevice => T("На другом устройстве", "Connected Elsewhere");
    public string NotifyLowBattery => T("Низкий заряд", "Low Battery Alert");
    public string LowBatteryThreshold => T("Порог уведомления", "Alert Threshold");

    // Other-Device Handoff Banner
    public string OtherDeviceStatus => T("Подключены к другому устройству", "Connected to another device");
    public string OtherDeviceQuestion => T("Подключить к этому ПК?", "Connect to this PC?");
    public string ConnectToPcButton => T("Подключить к ПК", "Connect to PC");
    public string ConnectingToPc => T("Подключение…", "Connecting…");
    public string LaterButton => T("Позже", "Later");

    // About
    public string AboutDeviceName => T("Имя", "Name");
    public string AboutModel => T("Модель", "Model");
    public string AboutHardwareId => T("ID оборудования", "Hardware ID");
    public string AboutFirmware => T("Прошивка", "Firmware");
    public string AboutControlStatus => T("Управление AirPods", "AirPods Control");

    public string ControlStatusActive => T("Активно", "Active");
    public string ControlStatusReady => T("Готово (ожидает AirPods)", "Ready (waiting for AirPods)");
    public string ControlStatusStarting => T("Запуск службы…", "Starting service…");
    public string ControlStatusRestart => T("Требуется перезагрузка ПК", "PC restart required");
    public string ControlStatusGuard => T("Защитный режим (исходный драйвер)", "Safe mode (native driver)");
    public string ControlStatusInactive => T("Служба не установлена", "Service not installed");

    // Developer Diagnostics
    public string DevExpandLabel => T("Диагностика службы Bluetooth", "Bluetooth Service Diagnostics");
    public string DevServiceLabel => T("Служба AerisService", "AerisService");
    public string DevAdapterLabel => T("Адаптер Bluetooth", "Bluetooth Adapter");
    public string DevOriginalDriverLabel => T("Исходный драйвер", "Original Driver");
    public string DevUsbIpLabel => T("Компонент usbip-win2", "usbip-win2 Component");
    public string DevAapChannelLabel => T("Канал AAP (PSM 0x1001)", "AAP Channel (PSM 0x1001)");
    public string DevBtnRetry => T("Повторить подключение", "Retry Connection");
    public string DevBtnLogs => T("Журнал службы", "Service Log");
    public string DevBtnRecover => T("Восстановить драйвер Bluetooth", "Restore Bluetooth Driver");
    public string DevStatusInstalled => T("Установлен", "Installed");
    public string DevStatusMissing => T("Не установлен", "Missing");
    public string DevStatusConnected => T("Подключён", "Connected");
    public string DevStatusDisconnected => T("Не подключён", "Disconnected");
    public string DevRecoveryNotFound => T("Утилита Aeris.Recovery.exe не найдена в папке программы.", "Aeris.Recovery.exe was not found in the application directory.");
    public string DevRetrySent => T("Запрос на переподключение отправлен службе AerisService.", "Reconnect request sent to AerisService.");

    public string FormatModeLabel(ListeningMode mode) => mode switch
    {
        ListeningMode.Off => ModeOff,
        ListeningMode.Transparency => ModeTransparency,
        ListeningMode.Adaptive => ModeAdaptive,
        ListeningMode.NoiseCancellation => ModeNoiseCancellation,
        _ => mode.ToString()
    };

    public string FormatEarSummary(EarDetectionState left, EarDetectionState right, bool isOverEar)
    {
        if (left == EarDetectionState.InEar || right == EarDetectionState.InEar)
            return StatusInEar;
        if (!isOverEar && left == EarDetectionState.InCase && right == EarDetectionState.InCase)
            return StatusInCase;
        return StatusConnected;
    }

    public string FormatServiceStatus(AerisServiceStatus status) => status switch
    {
        AerisServiceStatus.Running => T("Работает", "Running"),
        AerisServiceStatus.Starting => T("Запускается", "Starting"),
        AerisServiceStatus.NativeGuard => T("Защитный режим", "Safe Mode (Guard)"),
        AerisServiceStatus.RestartRequired => T("Ожидает перезагрузки", "Restart Required"),
        AerisServiceStatus.Unsupported => T("Адаптер не поддерживается", "Unsupported"),
        AerisServiceStatus.Stopped => T("Остановлена", "Stopped"),
        _ => T("Не установлена", "Not Installed")
    };

    public string DemoBannerDriverOn => T("AAP вкл.", "AAP On");
    public string DemoBannerDriverOff => T("AAP выкл.", "AAP Off");
    public string DemoToggleConnect => T("Вкл/Откл", "Toggle Conn");
    public string DemoPopupPreview => T("Попап", "Popup");

    // Onboarding / Welcome Experience
    public string WelcomeSkip => T("Пропустить", "Skip");
    public string WelcomeNext => T("Далее", "Continue");
    public string WelcomeStart => T("Начать работу", "Get Started");
    public string WelcomeReplayButton => T("Показать приветствие", "Replay Welcome Tour");

    public string WelcomeStep1Badge => T("НОВОЕ ПОКОЛЕНИЕ ДЛЯ WINDOWS 11", "DESIGNED FOR WINDOWS 11");
    public string WelcomeStep1Title => T("Добро пожаловать в Aeris", "Welcome to Aeris");
    public string WelcomeStep1Body => T(
        "Нативное управление Apple AirPods на Windows 11 в эстетике Liquid Glass — плавно, точно и без компромиссов.",
        "Native Apple AirPods control for Windows 11 in Liquid Glass aesthetics — fluid, precise, and effortless.");

    public string WelcomeStep2Title => T("Полный контроль режимов", "Hardware Noise Control");
    public string WelcomeStep2Body => T(
        "Переключайте шумоподавление, прозрачность и адаптивный режим в одно касание — с двусторонней синхронизацией и зарядом до 1%.",
        "Switch Noise Cancellation, Transparency, and Adaptive Audio in one tap — with two-way stem sync and 1% battery accuracy.");
    public string WelcomeStep2Pill1 => T("Secure Boot остаётся включённым", "Secure Boot stays ON");
    public string WelcomeStep2Pill2 => T("Точный заряд наушников и кейса (1%)", "Exact 1% earbuds & case battery");
    public string WelcomeStep2Pill3 => T("Поддержка всех 11 моделей AirPods", "Supports all 11 AirPods models");
    public string WelcomeStep2InteractiveHint => T("Нажмите на любой режим, чтобы попробовать физику", "Tap any mode to feel the spring physics");

    public string WelcomeStep3Title => T("Умная автоматизация", "Smart Automation");
    public string WelcomeStep3Body => T(
        "Aeris бережно подстраивается под ваши привычки, как на macOS и iPhone.",
        "Aeris adapts effortlessly to your workflow, just like on macOS and iPhone.");
    public string WelcomeFeat1Title => T("Автопауза при снятии", "Automatic Ear Detection");
    public string WelcomeFeat1Desc => T("Мгновенно ставит музыку и видео на паузу, когда вы вынимаете наушник.", "Automatically pauses media when you remove an earbud and resumes when inserted.");
    public string WelcomeFeat2Title => T("Умное аудио AirPods Pro", "Conversation & Adaptive Audio");
    public string WelcomeFeat2Desc => T("Распознавание разговора и персонализированная громкость для Pro 2/3 и AirPods 4 ANC.", "Conversation Awareness and Personalized Volume for Pro 2/3 and AirPods 4 ANC.");
    public string WelcomeFeat3Title => T("Попап и горячие клавиши", "Instant Pop-up & Hotkeys");
    public string WelcomeFeat3Desc => T("Элегантное окно при открытии кейса и мгновенный цикл режимов по Ctrl+Alt+N.", "Sleek connection pop-up when opening the case and instant mode cycling via Ctrl+Alt+N.");

    public string WelcomeStep4Title => T("Всё готово к работе", "You're All Set");
    public string WelcomeStep4Body => T(
        "Настройте запуск Aeris под себя. Любой параметр можно изменить позже в настройках.",
        "Customize how Aeris launches. You can change any preference later in Settings.");

    // Hardware Custom Equalizer (iOS 27 AACP 0x63)
    public string EqualizerTitle => T("Эквалайзер", "Equalizer");
    public string EqualizerRecommended => T("Рекомендуемый", "Recommended");
    public string EqualizerCustom => T("Пользовательский", "Custom");
    public string EqualizerReset => T("Сбросить", "Reset");
    public string EqualizerBandLow => T("НИЗКИЕ", "LOW");
    public string EqualizerBandMid => T("СРЕДНИЕ", "MID");
    public string EqualizerBandHigh => T("ВЫСОКИЕ", "HIGH");
    public string EqualizerDescription => T(
        "AirPods созданы для точной передачи музыки, фильмов, сериалов и вызовов. Если вы предпочитаете другой профиль звучания, можно настроить передачу любого воспроизводимого аудио. Настройки сохраняются прямо в памяти AirPods.",
        "AirPods are designed and engineered by Apple to faithfully represent music, TV shows and movies, and calls. If you prefer a different sound profile, you can customize how AirPods represent any audio played. Settings are saved directly on your AirPods.");
    public string EqualizerSyncedBadge => T("Сохранено в AirPods", "Saved on AirPods");
    public string EqualizerFirmwareHint => T(
        "Аппаратный эквалайзер требует прошивку AirPods с поддержкой iOS 27. Изменения отправляются напрямую в наушники.",
        "Hardware Equalizer requires iOS 27-era AirPods firmware. Changes are written directly to your AirPods.");
    public string EqualizerServiceRequiredHint => T(
        "Для настройки аппаратного эквалайзера необходим активный канал службы AerisService.",
        "An active AerisService control channel is required to configure the hardware Equalizer.");
    public string EqualizerNoMediaTitle => T("Воспроизведите аудио", "Play audio to audition");
    public string EqualizerNoMediaSubtitle => T("Настройки применяются мгновенно в AirPods", "Changes apply live directly on AirPods");
}

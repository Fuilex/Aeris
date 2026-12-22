using System.ComponentModel;
using System.IO;
using Aeris.Core.Models;
using Aeris.Core.Services;

namespace Aeris.App.Localization;

/// <summary>
/// Live Russian (default) / English / external JSON localization provider (W10 / W22).
/// Loads optional external language packs from locales/*.json without code changes.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Current { get; } = new();

    private readonly LocalizationCatalog _catalog = new();
    private string _language = "ru";

    public LocalizationCatalog Catalog => _catalog;

    public Loc()
    {
        try
        {
            string localesDir = Path.Combine(AppContext.BaseDirectory, "locales");
            _catalog.LoadFromDirectory(localesDir);
        }
        catch { }
    }

    public string Language
    {
        get => _language;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? "ru" : value.Trim().ToLowerInvariant();
            if (_language == normalized) return;
            _language = normalized;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    public bool IsEn => !string.Equals(_language, "ru", StringComparison.OrdinalIgnoreCase);

    public event PropertyChangedEventHandler? PropertyChanged;

    private string T(string ru, string en) => IsEn ? en : ru;

    public string Get(string key, string ruFallback, string enFallback) =>
        _catalog.TryGetString(_language, key, out var value) ? value : T(ruFallback, enFallback);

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
    public string SmoothScrollingLabel => T("Плавная прокрутка", "Smooth Scrolling");
    public string ReduceMotionLabel => T("Уменьшение движения", "Reduce Motion");
    public string ConnectionPopupLabel => T("Окно при подключении", "Connection Pop-up");
    public string ModelOverrideLabel => T("Изображение модели", "Device Artwork");
    public string ColorOverrideLabel => T("Цвет модели", "Device Color");
    public string AutoDetect => T("Автоопределение", "Automatic");
    public string OpenCustomAssets => T("Папка своих PNG", "Custom PNG Folder");
    public string OpenCustomIcons => T("Папка своих SVG", "Custom SVG Folder");

    // Headphones Settings
    public string AutoPauseLabel => T("Автопауза при снятии", "Auto-Pause on Remove");
    public string AutoPauseModeLabel => T("Режим автопаузы", "Auto-Pause Trigger");
    public string AutoPauseBothBuds => T("При снятии обоих", "Both buds out");
    public string AutoPauseOneBud => T("При снятии одного", "One bud out");
    public string AutoResumeLabel => T("Автовоспроизведение", "Auto-Resume on Insert");
    public string ConvWindowsDuckLabel => T("Приглушать медиа Windows", "Duck Windows Media");
    public string ConvDuckLevelLabel => T("Уровень при разговоре", "Lower Media To");
    public string OneBudAncLabel => T("Шумоподавление в одном наушнике", "Noise Cancellation with One AirPod");
    public string MicrophoneLabel => T("Микрофон", "Microphone");
    public string MicAutomatic => T("Автоматически", "Automatic");
    public string MicAlwaysLeft => T("Всегда левый", "Always Left");
    public string MicAlwaysRight => T("Всегда правый", "Always Right");
    public string AdaptiveStrengthLabel => T("Адаптивное аудио", "Adaptive Audio");
    public string AdaptiveLessNoise => T("Тише", "Less");
    public string AdaptiveMoreNoise => T("Громче", "More");
    public string ToneVolumeLabel => T("Громкость системных звуков", "Tone Volume");
    public string DevConversationDiagLabel => T("Разговор (0x28 / 0x4B)", "Conversation (0x28 / 0x4B)");
    public string HotkeysLabel => T("Горячая клавиша режима", "Mode Cycle Hotkey");
    public string HotkeyPressKeys => T("Нажмите клавиши…", "Press shortcut…");
    public string HotkeyDisabled => T("Откл.", "Off");
    public string HotkeyHint => T("Esc — отмена • Backspace — отключить", "Esc to cancel • Backspace to clear");
    public string HotkeyConflictHint => T("Комбинация занята другой программой", "Shortcut is already in use by another app");
    public string HotkeyReservedHint => Get("HotkeyReservedConflict", "Комбинация зарезервирована Windows", "Shortcut is reserved by Windows");
    public string HotkeyDuplicateHint(string actionName) => string.Format(Get("HotkeyDuplicateConflict", "Комбинация уже назначена на: {0}", "Shortcut is already bound to: {0}"), actionName);

    public string PressSpeedLabel => Get("PressSpeedLabel", "Скорость нажатий", "Press Speed");
    public string PressSpeedMaxLabel => Get("PressSpeedMaxLabel", "Скорость кнопки Max", "Max Button Speed");
    public string PressSpeedDefault => Get("PressSpeedDefault", "По умолчанию", "Default");
    public string PressSpeedSlower => Get("PressSpeedSlower", "Медленнее", "Slower");
    public string PressSpeedSlowest => Get("PressSpeedSlowest", "Самая медленная", "Slowest");

    public string HoldDurationLabel => Get("HoldDurationLabel", "Длительность удержания", "Press & Hold Duration");
    public string HoldDurationDefault => Get("HoldDurationDefault", "По умолчанию", "Default");
    public string HoldDurationShorter => Get("HoldDurationShorter", "Короче", "Shorter");
    public string HoldDurationShortest => Get("HoldDurationShortest", "Самая короткая", "Shortest");

    public string StemModesLabel => Get("StemModesLabel", "Переключение удержанием", "Press & Hold Cycles Through");
    public string StemModesHint => Get("StemModesHint", "Выберите минимум 2 доступных режима", "Select at least 2 supported modes");
    public string CasePopupLabel => Get("CasePopupLabel", "Окно при открытии кейса", "Case Open Pop-up");
    public string CaseOpenedStatus => Get("CaseOpenedStatus", "Кейс открыт", "Case Opened");
    public string HotkeySoundLabel => Get("HotkeySoundLabel", "Звук подтверждения клавиш", "Hotkey Feedback Sound");
    public string FollowWindowsAccentLabel => Get("FollowWindowsAccentLabel", "Акцентный цвет Windows", "Follow Windows Accent");
    public string PairSwitcherLabel => Get("PairSwitcherLabel", "Активная пара", "Active Pair");
    public string PairDisconnect => Get("PairDisconnect", "Отключить", "Disconnect");
    public string PairReconnect => Get("PairReconnect", "Переподключить", "Reconnect");
    public string PairForgetLocal => Get("PairForgetLocal", "Забыть профиль", "Forget Profile");
    public string PairingGuideTitle => Get("PairingGuideTitle", "Как подключить новые AirPods", "Pair New AirPods");

    public string FormatHotkeyAction(HotkeyActionKind action) => action switch
    {
        HotkeyActionKind.CycleListeningMode => T("Следующий режим прослушивания", "Next Listening Mode"),
        HotkeyActionKind.PreviousListeningMode => T("Предыдущий режим прослушивания", "Previous Listening Mode"),
        HotkeyActionKind.ModeOff => T("Режим: Выкл.", "Mode: Off"),
        HotkeyActionKind.ModeTransparency => T("Режим: Прозрачность", "Mode: Transparency"),
        HotkeyActionKind.ModeAdaptive => T("Режим: Адаптивный", "Mode: Adaptive"),
        HotkeyActionKind.ModeNoiseCancellation => T("Режим: Шумоподавление", "Mode: Noise Cancellation"),
        HotkeyActionKind.HoldTransparency => T("Удержание: Прозрачность", "Hold: Transparency"),
        HotkeyActionKind.ToggleConversationAwareness => T("Распознавание разговора", "Conversation Awareness"),
        HotkeyActionKind.ToggleMute => T("Выкл./вкл. звук AirPods", "Toggle Audio Mute"),
        HotkeyActionKind.ToggleMicMute => T("Выкл./вкл. микрофон", "Toggle Mic Mute"),
        HotkeyActionKind.ToggleConnect => T("Подключить / настройки", "Connect / Settings"),
        HotkeyActionKind.ConnectLast => T("Подключить последнюю пару", "Connect Last Pair"),
        HotkeyActionKind.DisconnectActive => T("Отключить активную пару", "Disconnect Active Pair"),
        HotkeyActionKind.ToggleWindow => T("Показать / скрыть окно", "Show / Hide Window"),
        HotkeyActionKind.CycleMicMode => T("Следующий режим микрофона", "Cycle Mic Mode"),
        HotkeyActionKind.ToggleMixer => T("Микшер устройств", "Toggle Mixer"),
        HotkeyActionKind.ToggleLowAudioLatency => T("Быстрый старт вывода", "Low Audio Latency"),
        HotkeyActionKind.ToggleLowMicLatency => T("Быстрый старт микрофона", "Low Mic Latency"),
        HotkeyActionKind.ToggleHandsFree => T("Режим Hands-Free", "Hands-Free Mode"),
        HotkeyActionKind.ToggleHearingAid => T("Слуховой аппарат", "Hearing Aid"),
        HotkeyActionKind.ToggleMediaAssist => T("Media Assist", "Media Assist"),
        _ => action.ToString()
    };

    // Find My (real iPhone AirPods locator)
    public string SectionAudioFindMy => T("ПОИСК AIRPODS", "FIND MY AIRPODS");
    public string FindMyTitle => T("Воспроизвести звук", "Play Sound");
    public string FindMyLeft => T("Левый", "Left");
    public string FindMyRight => T("Правый", "Right");
    public string FindMyBoth => T("Оба", "Both");
    public string FindMyStop => T("Стоп", "Stop");
    public string RenameSaveButton => T("Сохранить", "Save");
    public string RenameSavedHint => T("Имя записано в AirPods", "Saved to AirPods");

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
    public string DevBtnRetry => T("Переподключить", "Reconnect");
    public string DevBtnLogs => T("Журнал", "Logs");
    public string DevBtnCopy => T("Копировать отчёт", "Copy Report");
    public string DevCopiedHint => T("Диагностика скопирована в буфер обмена.", "Diagnostics copied to clipboard.");
    public string DevBtnRecover => T("Восстановить драйвер Bluetooth", "Restore Bluetooth Driver");
    public string DevStatusInstalled => T("Установлен", "Installed");
    public string DevStatusMissing => T("Не установлен", "Missing");
    public string DevStatusConnected => T("Подключён", "Connected");
    public string DevStatusDisconnected => T("Не подключён", "Disconnected");
    public string DevRecoveryNotFound => T("Утилита Aeris.Recovery.exe не найдена в папке программы.", "Aeris.Recovery.exe was not found in the application directory.");
    public string DevRetrySent => T("Запрос на переподключение отправлен службе AerisService.", "Reconnect request sent to AerisService.");

    // About App (bottom of Settings)
    public string SectionAboutApp => T("О ПРИЛОЖЕНИИ", "ABOUT AERIS");
    public string AboutAppDeveloper => T("Разработчик", "Developer");
    public string AboutAppLicense => T("Лицензия", "License");
    public string AboutAppCheckUpdates => T("Проверить обновления", "Check for Updates");
    public string AboutAppChecking => T("Проверка…", "Checking…");
    public string AboutAppUpToDate => T("Установлена последняя версия", "You're up to date");
    public string AboutAppUpdateAvailable => T("Доступно обновление", "Update available");
    public string AboutAppUpdateFailed => T("Не удалось проверить обновления", "Could not check for updates");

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
    public string WelcomeBegin => T("Начать", "Get Started");
    public string WelcomeStart => T("Начать работу", "Get Started");
    public string WelcomeReplayButton => T("Показать приветствие", "Replay Welcome Tour");

    public string WelcomeStep1Badge => T("НОВОЕ ПОКОЛЕНИЕ ДЛЯ WINDOWS 11", "DESIGNED FOR WINDOWS 11");
    public string WelcomeStep1Title => T("Добро пожаловать в Aeris", "Welcome to Aeris");
    public string WelcomeStep1Body => T(
        "Управляйте AirPods прямо из Windows.",
        "Control your AirPods right from Windows.");
    public string WelcomeListeningModesTitle => T("Режимы прослушивания", "Listening Modes");
    public string WelcomeContinue => T("Продолжить", "Continue");
    public string WelcomeAppearanceTitle => T("Внешний вид", "Appearance");
    public string WelcomeAppearanceBody => T(
        "Выберите тему и стиль фона. Все настройки можно изменить позже.",
        "Choose your theme and background style. You can change this anytime.");
    public string WelcomeModeShortOff => T("Шумоподавление и прозрачность выключены.", "Noise cancellation and transparency are off.");
    public string WelcomeModeShortTransparency => T("Слышно, что происходит вокруг.", "Hear what's happening around you.");
    public string WelcomeModeShortAdaptive => T("Динамически подстраивается под окружение.", "Dynamically adapts to your surroundings.");
    public string WelcomeModeShortAnc => T("Меньше фонового шума.", "Less background noise.");
    public string WelcomeModePreviewBadge => T(
        "Предпросмотр • Наушники не подключены",
        "Preview • No AirPods connected");
    public string WelcomeModeLiveBadge(string deviceName) => T(
        $"Реальное управление • {deviceName}",
        $"Live control • {deviceName}");
    public string WelcomeNoModesNotice(string modelName) => T(
        $"{modelName}: режимы шумоподавления не поддерживаются этой моделью",
        $"{modelName}: noise control modes are not supported on this model");

    public string WelcomeStep2Title => T("Управление звуком", "Sound Control");
    public string WelcomeStep2Body => T(
        "Мгновенное переключение режимов прослушивания с двусторонней синхронизацией прямо с наушниками.",
        "Switch listening modes effortlessly with real-time two-way sync directly with your AirPods.");
    public string WelcomeStep2Pill1 => T("Эквалайзер iOS 27", "iOS 27 Hardware EQ");
    public string WelcomeStep2Pill1Sub => T("В памяти AirPods", "Saved on AirPods");
    public string WelcomeStep2Pill2 => T("Заряд с точностью 1%", "1% Exact Battery");
    public string WelcomeStep2Pill2Sub => T("Наушники и кейс", "Buds & charging case");
    public string WelcomeStep2Pill3 => T("Все 11 моделей", "All 11 Models");
    public string WelcomeStep2Pill3Sub => T("AirPods, Pro и Max", "AirPods, Pro & Max");
    public string WelcomeStep2InteractiveHint => T("Нажмите на любой режим, чтобы попробовать", "Tap any mode to try it out");

    public string WelcomeModeDescOff => T("Стандартный режим без обработки окружающего шума", "Standard listening with noise control off");
    public string WelcomeModeDescTransparency => T("Естественное звучание окружающего мира вокруг вас", "Lets outside sound in so you can hear what's around you");
    public string WelcomeModeDescAdaptive => T("Динамически подстраивает шумоподавление под окружение", "Dynamically blends Transparency and Noise Cancellation");
    public string WelcomeModeDescAnc => T("Активно блокирует внешние шумы для полной тишины", "Actively blocks external noise for quiet focus");

    public string WelcomeStep3Title => T("Продумано до мелочей", "Designed to Feel Native");
    public string WelcomeStep3Body => T(
        "Все ключевые возможности AirPods работают на Windows так же естественно, как на macOS.",
        "Every essential AirPods capability works on Windows just as naturally as on macOS.");
    public string WelcomeFeatEqTitle => T("Аппаратный эквалайзер iOS 27", "Hardware iOS 27 Equalizer");
    public string WelcomeFeatEqDesc => T("3-полосный EQ с живым анализатором и сохранением профиля прямо в AirPods.", "3-band EQ with live spectrum analyzer saved directly to AirPods memory.");
    public string WelcomeFeat1Title => T("Автопауза при снятии", "Automatic Ear Detection");
    public string WelcomeFeat1Desc => T("Ставит воспроизведение на паузу при снятии наушника и возобновляет при возврате.", "Pauses media when you remove an earbud and resumes when placed back in.");
    public string WelcomeFeat2Title => T("Умное аудио AirPods Pro", "Smart Pro Audio");
    public string WelcomeFeat2Desc => T("Распознавание разговора и персонализированная громкость для Pro 2/3 и AirPods 4 ANC.", "Conversation Awareness and Personalized Volume for Pro 2/3 and AirPods 4 ANC.");
    public string WelcomeFeat3Title => T("Попап, переключение с iPhone и хоткеи", "Pop-up, Handoff & Hotkeys");
    public string WelcomeFeat3Desc => T("Окно подключения, быстрый перехват с другого устройства и цикл режимов по Ctrl+Alt+N.", "Instant connection card, one-click switch from iPhone, and Ctrl+Alt+N mode cycle.");

    public string WelcomeStep4Title => T("Всё готово", "You're All Set");
    public string WelcomeStep4Body => T(
        "Настройте параметры запуска Aeris. Все настройки доступны в любой момент из главного окна.",
        "Choose how Aeris starts on Windows. Every option stays editable anytime in Settings.");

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

using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Aeris.Setup;

public partial class MainWindow : Window
{
    private const int TotalSteps = 5;

    private readonly bool _isUninstallMode;
    private readonly SpringValue _rootScale = new(0.93, 0.86, 0.36);
    private readonly SpringValue _rootY = new(22.0, 0.88, 0.36);
    private readonly SpringValue _rootOpacity = new(0.0, 1.0, 0.24);
    private readonly SpringValue _stepProgress = new(0.0, 0.88, 0.38);
    private readonly SpringValue _backOpacity = new(0.0, 1.0, 0.20);
    private readonly SpringValue _progressSpring = new(0.0, 0.94, 0.34);
    private readonly SpringValue _doneBadgeScale = new(0.6, 0.68, 0.42);
    private readonly SpringValue[] _dotWidths = new SpringValue[4];

    private readonly Grid[] _steps;
    private readonly TranslateTransform[] _stepX;
    private readonly ScaleTransform[] _stepScale;
    private readonly Border[] _dots;
    private readonly StackPanel[] _phaseRows;
    private readonly Ellipse[] _phaseDots;

    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private bool _isEnglish;
    private bool _isDark;
    private int _currentStep;
    private bool _isBusy;
    private bool _isClosing;
    private bool _ambientHooked;
    private InstallResult? _installResult;

    public MainWindow(bool isUninstallMode = false)
    {
        InitializeComponent();
        _isUninstallMode = isUninstallMode;
        _isEnglish = !CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);
        _isDark = !SetupBackdropAndTheme.IsSystemLightTheme();

        _steps = [Step0, Step1, Step2, Step3, Step4];
        _stepX = [Step0X, Step1X, Step2X, Step3X, Step4X];
        _stepScale = [Step0Scale, Step1Scale, Step2Scale, Step3Scale, Step4Scale];
        _dots = [Dot0, Dot1, Dot2, Dot3];
        _phaseRows = [PhaseRow0, PhaseRow1, PhaseRow2, PhaseRow3, PhaseRow4];
        _phaseDots = [PhaseDot0, PhaseDot1, PhaseDot2, PhaseDot3, PhaseDot4];

        TxtInstallDir.Text = SetupEngine.GetDefaultInstallDir();

        SetupSprings();
        SetupNoiseOverlay();

        SpringTicker.AttachPressScale(BtnNext, 0.96);
        SpringTicker.AttachPressScale(BtnBack, 0.96);
        SpringTicker.AttachPressScale(BtnBrowse, 0.96);
        SpringTicker.AttachPressScale(BtnFinishPrimary, 0.96);
        SpringTicker.AttachPressScale(BtnFinishSecondary, 0.96);
        SpringTicker.AttachPressScale(BtnUninstConfirm, 0.96);
        SpringTicker.AttachPressScale(BtnClose, 0.90);

        if (_isUninstallMode)
        {
            InstallWizardHost.Visibility = Visibility.Collapsed;
            BottomNavBar.Visibility = Visibility.Collapsed;
            UninstallHost.Visibility = Visibility.Visible;
        }

        SourceInitialized += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            RefreshLocalization();
            StartAmbient();
            AnimateEnter();
        };
        Closed += (_, _) => StopAmbient();
    }

    private string T(string ru, string en) => _isEnglish ? en : ru;

    private void SetupSprings()
    {
        _rootScale.Updated = (v, _) => { RootScale.ScaleX = v; RootScale.ScaleY = v; };
        _rootY.Updated = (v, _) => RootTranslate.Y = v;
        _rootOpacity.Updated = (v, _) => WindowSurface.Opacity = Math.Clamp(v, 0, 1);
        _rootOpacity.Settled = () =>
        {
            if (_isClosing && _rootOpacity.Target == 0)
                Close();
        };

        _backOpacity.Updated = (v, _) =>
        {
            double c = Math.Clamp(v, 0, 1);
            BtnBack.Opacity = c;
            BtnBack.IsHitTestVisible = c > 0.25 && !_isBusy;
        };

        _stepProgress.Updated = (p, _) => UpdateCarousel(p);

        _progressSpring.Updated = (pct, _) =>
        {
            double clamped = Math.Clamp(pct, 0, 100);
            double trackW = ProgressTrack.ActualWidth > 20 ? ProgressTrack.ActualWidth : 512;
            ProgressFill.Width = Math.Max(12, trackW * (clamped / 100.0));
            TxtProgPercent.Text = $"{(int)Math.Round(clamped)}%";

            if (_isUninstallMode)
            {
                double uTrackW = UninstTrack.ActualWidth > 20 ? UninstTrack.ActualWidth : 420;
                UninstFill.Width = Math.Max(10, uTrackW * (clamped / 100.0));
            }
        };

        _doneBadgeScale.Updated = (s, _) => { DoneBadgeScale.ScaleX = s; DoneBadgeScale.ScaleY = s; };

        for (int i = 0; i < 4; i++)
        {
            int idx = i;
            _dotWidths[i] = new SpringValue(i == 0 ? 24.0 : 7.0, 0.78, 0.28)
            {
                Updated = (w, _) => _dots[idx].Width = Math.Max(7.0, w)
            };
        }
    }

    private void SetupNoiseOverlay()
    {
        try
        {
            var bmp = new BitmapImage(new Uri("pack://application:,,,/Assets/glass-noise.png"));
            NoiseOverlay.Fill = new ImageBrush(bmp)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 256, 256),
                ViewportUnits = BrushMappingMode.Absolute
            };
        }
        catch { }
    }

    private void ApplyTheme()
    {
        SetupBackdropAndTheme.Apply(this, _isDark);
        Orb1.Opacity = _isDark ? 0.34 : 0.22;
        Orb2.Opacity = _isDark ? 0.22 : 0.14;
        BtnThemeToggle.Content = _isDark ? "☀" : "☾";
        UpdateDotBrushes();
    }

    private void AnimateEnter()
    {
        if (SpringTicker.ReduceMotion)
        {
            _rootScale.SnapTo(1.0);
            _rootY.SnapTo(0.0);
            _rootOpacity.SnapTo(1.0);
            UpdateCarousel(0.0);
            return;
        }
        _rootScale.SnapTo(0.92);
        _rootY.SnapTo(24.0);
        _rootOpacity.SnapTo(0.0);
        _rootScale.SetTarget(1.0);
        _rootY.SetTarget(0.0);
        _rootOpacity.SetTarget(1.0);
    }

    private void AnimateClose()
    {
        if (_isBusy || _isClosing) return;
        _isClosing = true;
        StopAmbient();
        if (SpringTicker.ReduceMotion)
        {
            Close();
            return;
        }
        _rootScale.Configure(0.96, 0.20);
        _rootY.Configure(0.96, 0.20);
        _rootOpacity.Configure(1.0, 0.16);
        _rootScale.SetTarget(0.94);
        _rootY.SetTarget(14.0);
        _rootOpacity.SetTarget(0.0);
    }

    private void StartAmbient()
    {
        if (_ambientHooked) return;
        _ambientHooked = true;
        CompositionTarget.Rendering += OnAmbientTick;
    }

    private void StopAmbient()
    {
        if (!_ambientHooked) return;
        _ambientHooked = false;
        CompositionTarget.Rendering -= OnAmbientTick;
    }

    private void OnAmbientTick(object? sender, EventArgs e)
    {
        if (SpringTicker.ReduceMotion) return;
        double t = _clock.Elapsed.TotalSeconds;

        Orb1Move.X = Math.Sin(t * 0.42) * 36.0;
        Orb1Move.Y = Math.Cos(t * 0.33) * 18.0;
        Orb2Move.X = Math.Cos(t * 0.38) * 28.0;
        Orb2Move.Y = Math.Sin(t * 0.48) * 18.0;

        if (_currentStep == 0 && !_isUninstallMode)
        {
            HeroFloat.Y = Math.Sin(t * 1.4) * 5.5;
            double b = 1.0 + Math.Sin(t * 1.4 - 0.5) * 0.015;
            HeroBreath.ScaleX = b;
            HeroBreath.ScaleY = b;
        }
        else if (_currentStep == 3)
        {
            double p = 1.0 + Math.Sin(t * 3.0) * 0.04;
            InstallIconPulse.ScaleX = p;
            InstallIconPulse.ScaleY = p;
        }
    }

    private void GoToStep(int step)
    {
        int clamped = Math.Clamp(step, 0, TotalSteps - 1);
        _currentStep = clamped;
        RefreshNavButtons();

        if (SpringTicker.ReduceMotion)
        {
            _stepProgress.SnapTo(_currentStep);
            _backOpacity.SnapTo(_currentStep is 1 or 2 ? 1.0 : 0.0);
            for (int i = 0; i < 4; i++)
                _dotWidths[i].SnapTo(i == Math.Min(_currentStep, 3) ? 24.0 : 7.0);
        }
        else
        {
            _stepProgress.SetTarget(_currentStep);
            _backOpacity.SetTarget(_currentStep is 1 or 2 ? 1.0 : 0.0);
            for (int i = 0; i < 4; i++)
                _dotWidths[i].SetTarget(i == Math.Min(_currentStep, 3) ? 24.0 : 7.0);
        }

        BottomNavBar.Visibility = _currentStep >= 3 ? Visibility.Collapsed : Visibility.Visible;
        UpdateDotBrushes();
    }

    private void UpdateCarousel(double p)
    {
        double w = ActualWidth > 200 ? ActualWidth : Width;
        for (int i = 0; i < TotalSteps; i++)
        {
            double delta = i - p;
            double abs = Math.Abs(delta);
            _stepX[i].X = delta * (w * 0.94);
            double scale = Math.Clamp(1.0 - abs * 0.06, 0.90, 1.0);
            _stepScale[i].ScaleX = scale;
            _stepScale[i].ScaleY = scale;
            _steps[i].Opacity = Math.Clamp(1.0 - abs * 1.25, 0.0, 1.0);
            _steps[i].IsHitTestVisible = abs < 0.25;
        }
    }

    private void UpdateDotBrushes()
    {
        var accent = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["AccentBrush"];
        var track = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["TrackBrush"];
        int activeIdx = Math.Min(_currentStep, 3);
        for (int i = 0; i < 4; i++)
            _dots[i].Background = i == activeIdx ? accent : track;
    }

    private void RefreshNavButtons()
    {
        BtnBack.Content = T("Назад", "Back");
        BtnNext.Content = _currentStep switch
        {
            0 => T("Начать установку", "Get Started"),
            1 => T("Далее", "Continue"),
            2 => T("Установить", "Install"),
            _ => T("Далее", "Continue")
        };

        BtnNext.IsEnabled = _currentStep != 1 || ToggleConsent.IsChecked == true;
    }

    private void RefreshLocalization()
    {
        Title = _isUninstallMode
            ? T("Aeris — Удаление", "Aeris — Uninstall")
            : T("Aeris 2.2 — Установка", "Aeris 2.2 — Setup");
        BtnLangToggle.Content = _isEnglish ? "RU" : "EN";

        TxtWelcomeBadge.Text = T("УСТАНОВЩИК AERIS 2.2 • WINDOWS 11 X64", "AERIS 2.2 INSTALLER • WINDOWS 11 X64");
        TxtWelcomeTitle.Text = T("Добро пожаловать в Aeris", "Welcome to Aeris");
        TxtWelcomeSub.Text = T(
            "Нативное управление Apple AirPods для Windows 11 в эстетике Liquid Glass — с аппаратным шумоподавлением и точным зарядом 1%.",
            "Native Apple AirPods companion for Windows 11 in Liquid Glass aesthetics — with hardware noise control and 1% battery accuracy.");
        Chip1.Text = T("✦ Liquid Glass 240 Гц", "✦ Liquid Glass 240 Hz");
        Chip2.Text = "✓ Secure Boot ON";
        Chip3.Text = T("⚡ Заряд 1% и ANC", "⚡ 1% Battery & ANC");

        TxtBtTitle.Text = T("Настройка Bluetooth-адаптера", "Bluetooth Adapter Setup");
        TxtBtSub.Text = T("Безопасное подключение управления AirPods без отключения Secure Boot", "Secure AirPods control without disabling Secure Boot");
        TxtBtIntro.Text = T(
            "Aeris использует встроенный драйвер Microsoft WinUSB и подписанный компонент usbip-win2 0.9.8.1 для прямого канала AAP (PSM 0x1001):",
            "Aeris uses Microsoft's built-in WinUSB driver together with signed usbip-win2 0.9.8.1 for the direct AAP control channel (PSM 0x1001):");
        TxtBtBullet1.Text = T(
            "Secure Boot остаётся включённым; Test Signing Mode никогда не включается.",
            "Secure Boot stays ON; Test Signing Mode is never enabled.");
        TxtBtBullet2.Text = T(
            "Мыши, клавиатуры, колонки и другие Bluetooth-устройства продолжат работать через штатный стек Windows.",
            "Mice, keyboards, speakers, and all other Bluetooth devices keep working via Windows' native Bluetooth stack.");
        TxtBtBullet3.Text = T(
            "Снимок исходного драйвера сохраняется автоматически; 3-сбойный Guard и деинсталлятор всегда вернут его обратно.",
            "Your original driver configuration is backed up automatically; a 3-failure Guard and uninstaller always restore it.");
        TxtBtBullet4.Text = T(
            "В меню «Пуск» устанавливается отдельная утилита «Восстановление Bluetooth (Aeris)».",
            "A standalone \"Restore Bluetooth Driver (Aeris)\" utility is added to the Start Menu.");
        TxtBtConsent.Text = T(
            "Я понимаю и согласен настроить Bluetooth-адаптер для работы Aeris",
            "I understand and consent to configuring the Bluetooth adapter for Aeris");

        TxtOptTitle.Text = T("Параметры установки", "Installation Options");
        TxtOptSub.Text = T("Выберите папку и дополнительные параметры запуска", "Choose install folder and startup preferences");
        TxtOptFolderLabel.Text = T("ПАПКА УСТАНОВКИ", "DESTINATION FOLDER");
        BtnBrowse.Content = T("Обзор…", "Browse…");
        LblOptDesktop.Text = T("Создать ярлык на рабочем столе", "Create a desktop shortcut");
        LblOptAutoStart.Text = T("Запускать Aeris вместе с Windows", "Launch Aeris with Windows");
        TxtOptLicenseNote.Text = T("Aeris распространяется под открытой лицензией GNU GPL-3.0.", "Aeris is open-source software licensed under GNU GPL-3.0.");

        TxtProgTitle.Text = T("Установка Aeris…", "Installing Aeris…");
        TxtPhase0.Text = T("Подготовка и остановка предыдущей версии", "Preparing and stopping previous version");
        TxtPhase1.Text = T("Распаковка Aeris.exe, службы и утилиты восстановления", "Extracting Aeris.exe, service, and recovery utility");
        TxtPhase2.Text = T("Проверка SHA-256 и настройка usbip-win2 0.9.8.1", "Verifying SHA-256 and configuring usbip-win2 0.9.8.1");
        TxtPhase3.Text = T("Регистрация фоновой службы AerisService", "Registering AerisService background service");
        TxtPhase4.Text = T("Создание ярлыков и регистрация в Windows", "Creating shortcuts and Windows registration");

        TxtUninstTitle.Text = T("Удаление Aeris", "Uninstall Aeris");
        TxtUninstBody.Text = T(
            "Служба AerisService будет остановлена и удалена, а ваш Bluetooth-адаптер автоматически вернётся на штатный драйвер Windows.",
            "AerisService will be stopped and removed, and your Bluetooth adapter will be restored to Windows' native driver automatically.");
        BtnUninstCancel.Content = T("Отмена", "Cancel");
        BtnUninstConfirm.Content = T("Удалить Aeris", "Uninstall Aeris");

        if (_installResult is not null)
            RenderCompletionState(_installResult);

        RefreshNavButtons();
    }

    private void UpdatePhaseChecklist(int activePhase)
    {
        var success = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["SuccessBrush"];
        var accent = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["AccentBrush"];
        var track = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["TrackBrush"];

        for (int i = 0; i < _phaseRows.Length; i++)
        {
            if (i < activePhase)
            {
                _phaseRows[i].Opacity = 1.0;
                _phaseDots[i].Fill = success;
            }
            else if (i == activePhase)
            {
                _phaseRows[i].Opacity = 1.0;
                _phaseDots[i].Fill = accent;
            }
            else
            {
                _phaseRows[i].Opacity = 0.42;
                _phaseDots[i].Fill = track;
            }
        }
    }

    private async Task StartInstallationAsync()
    {
        _isBusy = true;
        BtnClose.IsEnabled = false;
        GoToStep(3);
        _progressSpring.SnapTo(0);
        UpdatePhaseChecklist(0);

        var opts = new InstallOptions
        {
            InstallDir = string.IsNullOrWhiteSpace(TxtInstallDir.Text) ? SetupEngine.GetDefaultInstallDir() : TxtInstallDir.Text.Trim(),
            CreateDesktopShortcut = ToggleDesktop.IsChecked == true,
            AutoStart = ToggleAutoStart.IsChecked == true,
            IsEnglish = _isEnglish
        };

        var result = await Task.Run(() => SetupEngine.InstallAsync(opts, (pct, phase, status) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _progressSpring.SetTarget(pct);
                TxtProgStatus.Text = status;
                UpdatePhaseChecklist(phase);
            });
        }));

        _installResult = result;
        _isBusy = false;
        BtnClose.IsEnabled = true;

        await Task.Delay(380);
        RenderCompletionState(result);
        GoToStep(4);

        if (!SpringTicker.ReduceMotion)
        {
            _doneBadgeScale.SnapTo(0.55);
            _doneBadgeScale.SetTarget(1.0);
        }
        else
        {
            _doneBadgeScale.SnapTo(1.0);
        }
    }

    private void RenderCompletionState(InstallResult result)
    {
        if (result.Success)
        {
            var green = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["SuccessBrush"];
            DoneBadge.BorderBrush = green;
            DoneBadge.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x2A, 0x30, 0xD1, 0x58));
            DoneBadgeIcon.Stroke = green;
            DoneBadgeIcon.Data = (Geometry)System.Windows.Application.Current.Resources["IconCheck"];

            if (result.RestartRequired)
            {
                TxtDoneTitle.Text = T("Установка завершена!", "Installation Complete!");
                TxtDoneBody.Text = T(
                    "Подписанный драйвер usbip-win2 0.9.8.1 установлен. Перезагрузите компьютер, чтобы активировать службу управления AirPods.",
                    "Signed usbip-win2 0.9.8.1 has been installed. Restart your PC to activate the AirPods control service.");
                BtnFinishPrimary.Content = T("Перезагрузить сейчас", "Restart Now");
                BtnFinishSecondary.Content = T("Позже", "Restart Later");
            }
            else
            {
                TxtDoneTitle.Text = T("Aeris установлен!", "Aeris Is Ready!");
                TxtDoneBody.Text = T(
                    "Все компоненты и служба Bluetooth настроены. Запустите Aeris, чтобы открыть приветственное окно и подключить AirPods.",
                    "All components and the Bluetooth service are ready. Launch Aeris to see the welcome tour and connect your AirPods.");
                BtnFinishPrimary.Content = T("Запустить Aeris", "Launch Aeris");
                BtnFinishSecondary.Content = T("Закрыть", "Close");
            }
            BtnFinishPrimary.Visibility = Visibility.Visible;
        }
        else
        {
            var red = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["DangerBrush"];
            DoneBadge.BorderBrush = red;
            DoneBadge.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x2A, 0xFF, 0x45, 0x3A));
            DoneBadgeIcon.Stroke = red;
            DoneBadgeIcon.Data = (Geometry)System.Windows.Application.Current.Resources["IconClose"];

            TxtDoneTitle.Text = T("Ошибка установки", "Installation Failed");
            TxtDoneBody.Text = result.ErrorMessage ?? T("Произошла непредвиденная ошибка.", "An unexpected error occurred.");
            BtnFinishPrimary.Visibility = Visibility.Collapsed;
            BtnFinishSecondary.Content = T("Закрыть", "Close");
        }
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnLangToggleClick(object sender, RoutedEventArgs e)
    {
        _isEnglish = !_isEnglish;
        RefreshLocalization();
    }

    private void OnThemeToggleClick(object sender, RoutedEventArgs e)
    {
        _isDark = !_isDark;
        ApplyTheme();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => AnimateClose();

    private void OnConsentToggled(object sender, RoutedEventArgs e) => RefreshNavButtons();

    private void OnConsentCardClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsInsideToggle(dep))
            return;
        ToggleConsent.IsChecked = !(ToggleConsent.IsChecked == true);
        RefreshNavButtons();
    }

    private static bool IsInsideToggle(DependencyObject? obj)
    {
        while (obj is not null)
        {
            if (obj is System.Windows.Controls.Primitives.ToggleButton) return true;
            obj = VisualTreeHelper.GetParent(obj);
        }
        return false;
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            InitialDirectory = System.IO.Directory.Exists(TxtInstallDir.Text) ? TxtInstallDir.Text : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Title = T("Выберите папку для установки Aeris", "Select installation folder for Aeris")
        };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            string chosen = dlg.FolderName.TrimEnd('\\');
            if (!chosen.EndsWith("Aeris", StringComparison.OrdinalIgnoreCase))
                chosen = System.IO.Path.Combine(chosen, "Aeris");
            TxtInstallDir.Text = chosen;
        }
    }

    private async void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        if (_currentStep == 2)
        {
            await StartInstallationAsync();
            return;
        }
        GoToStep(_currentStep + 1);
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _currentStep <= 0) return;
        GoToStep(_currentStep - 1);
    }

    private void OnFinishPrimaryClick(object sender, RoutedEventArgs e)
    {
        if (_installResult is null || !_installResult.Success)
        {
            AnimateClose();
            return;
        }

        if (_installResult.RestartRequired)
        {
            SetupEngine.InitiateReboot();
            Close();
            return;
        }

        string dir = string.IsNullOrWhiteSpace(TxtInstallDir.Text) ? SetupEngine.GetDefaultInstallDir() : TxtInstallDir.Text.Trim();
        SetupEngine.LaunchAerisDeElevated(dir);
        AnimateClose();
    }

    private void OnFinishSecondaryClick(object sender, RoutedEventArgs e) => AnimateClose();

    private async void OnConfirmUninstallClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        _isBusy = true;
        BtnClose.IsEnabled = false;
        UninstButtons.Visibility = Visibility.Collapsed;
        UninstProgressWrap.Visibility = Visibility.Visible;
        _progressSpring.SnapTo(0);

        string? error = await Task.Run(() => SetupEngine.UninstallAsync((pct, status) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _progressSpring.SetTarget(pct);
                TxtUninstStatus.Text = status;
            });
        }, _isEnglish));

        _isBusy = false;
        BtnClose.IsEnabled = true;

        TxtUninstTitle.Text = error is null
            ? T("Aeris удалён", "Aeris Removed")
            : T("Ошибка удаления", "Uninstall Error");
        TxtUninstBody.Text = error ?? T(
            "Служба удалена, исходный драйвер Bluetooth восстановлен.",
            "The service has been removed and your native Bluetooth driver has been restored.");

        BtnUninstConfirm.Visibility = Visibility.Collapsed;
        BtnUninstCancel.Content = T("Закрыть", "Close");
        UninstButtons.Visibility = Visibility.Visible;
    }
}

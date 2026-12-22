using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Aeris.Setup;

public partial class MainWindow : Window
{
    private const int TotalSteps = 5;
    private static readonly BitmapCache SlideCache = new(1.0);

    private readonly bool _isUninstallMode;
    private readonly string? _explicitFramesDir;
    private readonly SetupFramePlayer _heroFramePlayer = new();
    private readonly SpringValue _windowScale = new(0.96, 0.92, 0.24);
    private readonly SpringValue _windowOpacity = new(0.0, 1.0, 0.18);
    private readonly SpringValue _stepProgress = new(0.0, 0.94, 0.30);
    private readonly SpringValue _backOpacity = new(0.0, 1.0, 0.18);
    private readonly SpringValue _navBarOpacity = new(1.0, 1.0, 0.20);
    private readonly SpringValue _progressSpring = new(0.0, 0.98, 0.36);
    private readonly SpringValue _doneBadgeScale = new(0.84, 0.78, 0.30);
    private readonly SpringValue _doneContentY = new(14.0, 0.88, 0.30);
    private readonly SpringValue[] _dotWidths = new SpringValue[4];

    private readonly Grid[] _steps;
    private readonly TranslateTransform[] _stepX;
    private readonly ScaleTransform[] _stepScale;
    private readonly Border[] _dots;

    private bool _isEnglish;
    private bool _isDark;
    private int _currentStep;
    private int _lastPercentShown = -1;
    private bool _isBusy;
    private InstallResult? _installResult;

    public MainWindow(bool isUninstallMode = false, string? explicitFramesDir = null)
    {
        InitializeComponent();
        _isUninstallMode = isUninstallMode;
        _explicitFramesDir = explicitFramesDir;
        _isEnglish = !CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);
        _isDark = !SetupBackdropAndTheme.IsSystemLightTheme();

        _steps = [Step0, Step1, Step2, Step3, Step4];
        _stepX = [Step0X, Step1X, Step2X, Step3X, Step4X];
        _stepScale = [Step0Scale, Step1Scale, Step2Scale, Step3Scale, Step4Scale];
        _dots = [Dot0, Dot1, Dot2, Dot3];

        TxtInstallDir.Text = SetupEngine.GetDefaultInstallDir();

        SetupSprings();

        SpringTicker.AttachPressScale(BtnNext, 0.96);
        SpringTicker.AttachPressScale(BtnBack, 0.96);
        SpringTicker.AttachPressScale(BtnBrowse, 0.96);
        SpringTicker.AttachPressScale(BtnFinishPrimary, 0.96);
        SpringTicker.AttachPressScale(BtnFinishSecondary, 0.96);
        SpringTicker.AttachPressScale(BtnUninstConfirm, 0.96);
        SpringTicker.AttachPressScale(BtnUninstCancel, 0.96);
        SpringTicker.AttachPressScale(BtnLangToggle, 0.93);
        SpringTicker.AttachPressScale(BtnThemeToggle, 0.90);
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
            UpdateCarousel(0.0);

            if (!SpringTicker.ReduceMotion)
            {
                WindowSurface.CacheMode = SlideCache;
                _windowScale.SnapTo(0.96);
                _windowOpacity.SnapTo(0.0);
                _windowScale.SetTarget(1.0);
                _windowOpacity.SetTarget(1.0);
            }
            else
            {
                _windowScale.SnapTo(1.0);
                _windowOpacity.SnapTo(1.0);
            }

            if (!_isUninstallMode)
            {
                bool started = _heroFramePlayer.TryStartOpenSequence(
                    SetupHeroImage,
                    _explicitFramesDir,
                    reduceMotion: SpringTicker.ReduceMotion,
                    stopFrame: 77);
                if (started)
                {
                    // Expand 539x582 sequence canvas so transparent top/bottom margins extend outside the 218 DIP slot
                    // and the visible AirPods case fills the hero area cleanly at full Apple scale.
                    SetupHeroImage.Width = 356;
                    SetupHeroImage.Height = 384;
                    SetupHeroImage.Margin = new Thickness(0, -80, 0, -86);
                }
            }
        };
        Closed += (_, _) => _heroFramePlayer.Dispose();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
            _heroFramePlayer.Pause();
        else if (_currentStep == 0 && !_isUninstallMode)
            _heroFramePlayer.Resume();
    }

    private string T(string ru, string en) => _isEnglish ? en : ru;

    private void SetupSprings()
    {
        _windowScale.Updated = (s, _) => { WindowEnterScale.ScaleX = s; WindowEnterScale.ScaleY = s; };
        _windowScale.Settled = () => WindowSurface.CacheMode = null;
        _windowOpacity.Updated = (o, _) => WindowSurface.Opacity = Math.Clamp(o, 0, 1);

        _backOpacity.Updated = (v, _) =>
        {
            double c = Math.Clamp(v, 0, 1);
            BtnBack.Opacity = c;
            BtnBack.IsHitTestVisible = c > 0.25 && !_isBusy;
        };

        _navBarOpacity.Updated = (v, _) =>
        {
            double c = Math.Clamp(v, 0, 1);
            BottomNavBar.Opacity = c;
            BottomNavBar.IsHitTestVisible = c > 0.25;
            if (c <= 0.01 && _currentStep >= 3)
                BottomNavBar.Visibility = Visibility.Collapsed;
        };

        _stepProgress.Updated = (p, _) => UpdateCarousel(p);
        _stepProgress.Settled = () =>
        {
            for (int i = 0; i < TotalSteps; i++)
            {
                _steps[i].CacheMode = null;
                bool active = i == _currentStep;
                _steps[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                _steps[i].Opacity = active ? 1.0 : 0.0;
                _stepScale[i].ScaleX = active ? 1.0 : 0.97;
                _stepScale[i].ScaleY = active ? 1.0 : 0.97;
                _steps[i].IsHitTestVisible = active;
            }
        };

        // Pure GPU ScaleTransform.ScaleX progress: zero layout pass, integer-guarded text updates!
        _progressSpring.Updated = (pct, _) =>
        {
            double clamped = Math.Clamp(pct, 0, 100);
            double scale = Math.Max(0.02, clamped / 100.0);
            ProgressScaleX.ScaleX = scale;

            int rounded = (int)Math.Round(clamped);
            if (rounded != _lastPercentShown)
            {
                _lastPercentShown = rounded;
                TxtProgPercent.Text = $"{rounded}%";
                UpdateInstallStageIndicators(rounded);
            }

            if (_isUninstallMode)
                UninstScaleX.ScaleX = scale;
        };

        _doneBadgeScale.Updated = (s, _) => { DoneBadgeScale.ScaleX = s; DoneBadgeScale.ScaleY = s; };
        _doneContentY.Updated = (y, _) => DoneContentY.Y = y;

        for (int i = 0; i < 4; i++)
        {
            int idx = i;
            _dotWidths[i] = new SpringValue(i == 0 ? 22.0 : 6.0, 0.90, 0.24)
            {
                Updated = (w, _) => _dots[idx].Width = Math.Max(6.0, w)
            };
        }
    }

    private void ApplyTheme()
    {
        SetupBackdropAndTheme.Apply(this, _isDark);
        BackdropGlowTop.Opacity = _isDark ? 0.16 : 0.08;
        ThemeToggleIcon.Data = (Geometry)Application.Current.Resources[_isDark ? "IconSun" : "IconMoon"];
        UpdateDotBrushes();
        UpdateInstallStageIndicators(Math.Max(0, _lastPercentShown));
    }

    private void UpdateInstallStageIndicators(int percent)
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var success = (Brush)Application.Current.Resources["SuccessBrush"];
        var track = (Brush)Application.Current.Resources["TrackBrush"];
        var primary = (Brush)Application.Current.Resources["PrimaryTextBrush"];
        var tertiary = (Brush)Application.Current.Resources["TertiaryTextBrush"];

        int activeStage = percent >= 96 ? 3 : percent >= 65 ? 2 : percent >= 30 ? 1 : 0;
        var dots = new[] { StageDot0, StageDot1, StageDot2, StageDot3 };
        var lbls = new[] { StageLbl0, StageLbl1, StageLbl2, StageLbl3 };

        for (int i = 0; i < 4; i++)
        {
            if (i < activeStage || (percent >= 100 && i == 3))
            {
                dots[i].Fill = success;
                lbls[i].Foreground = primary;
            }
            else if (i == activeStage)
            {
                dots[i].Fill = accent;
                lbls[i].Foreground = primary;
            }
            else
            {
                dots[i].Fill = track;
                lbls[i].Foreground = tertiary;
            }
        }
    }

    private void GoToStep(int step)
    {
        int prev = _currentStep;
        int clamped = Math.Clamp(step, 0, TotalSteps - 1);
        _currentStep = clamped;
        if (_currentStep != 0)
            _heroFramePlayer.Stop();
        RefreshNavButtons();

        bool showNav = _currentStep < 3;
        if (showNav)
            BottomNavBar.Visibility = Visibility.Visible;
        UpdateDotBrushes();

        if (SpringTicker.ReduceMotion)
        {
            _stepProgress.SnapTo(_currentStep);
            _backOpacity.SnapTo(_currentStep is 1 or 2 ? 1.0 : 0.0);
            _navBarOpacity.SnapTo(showNav ? 1.0 : 0.0);
            BottomNavBar.Visibility = showNav ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < 4; i++)
                _dotWidths[i].SnapTo(i == Math.Min(_currentStep, 3) ? 22.0 : 6.0);
            for (int i = 0; i < TotalSteps; i++)
            {
                _steps[i].Visibility = i == _currentStep ? Visibility.Visible : Visibility.Collapsed;
                _steps[i].Opacity = i == _currentStep ? 1.0 : 0.0;
                _stepScale[i].ScaleX = 1.0;
                _stepScale[i].ScaleY = 1.0;
                _steps[i].IsHitTestVisible = i == _currentStep;
            }
            return;
        }

        // GPU-cache only the two participating slides during transition
        _steps[prev].Visibility = Visibility.Visible;
        _steps[_currentStep].Visibility = Visibility.Visible;
        _steps[prev].CacheMode = SlideCache;
        _steps[_currentStep].CacheMode = SlideCache;

        _stepProgress.SetTarget(_currentStep);
        _backOpacity.SetTarget(_currentStep is 1 or 2 ? 1.0 : 0.0);
        _navBarOpacity.SetTarget(showNav ? 1.0 : 0.0);
        for (int i = 0; i < 4; i++)
            _dotWidths[i].SetTarget(i == Math.Min(_currentStep, 3) ? 22.0 : 6.0);
    }

    private void UpdateCarousel(double p)
    {
        double w = ActualWidth > 200 ? ActualWidth : Width;
        for (int i = 0; i < TotalSteps; i++)
        {
            if (_steps[i].Visibility != Visibility.Visible)
                continue;
            double delta = i - p;
            double abs = Math.Abs(delta);
            _stepX[i].X = delta * (w * 0.86);
            double scale = Math.Clamp(1.0 - abs * 0.035, 0.95, 1.0);
            _stepScale[i].ScaleX = scale;
            _stepScale[i].ScaleY = scale;
            _steps[i].Opacity = Math.Clamp(1.0 - abs * 1.18, 0.0, 1.0);
            _steps[i].IsHitTestVisible = abs < 0.2;
        }
    }

    private void UpdateDotBrushes()
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var track = (Brush)Application.Current.Resources["TrackBrush"];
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
            : T("Aeris 3.0 — Установка", "Aeris 3.0 — Setup");
        TxtLangCode.Text = _isEnglish ? "RU" : "EN";

        TxtWelcomeTitle.Text = T("Добро пожаловать в Aeris", "Welcome to Aeris");
        TxtWelcomeSub.Text = T(
            "Управление Apple AirPods для Windows 11 с шумоподавлением, аппаратным эквалайзером и точным зарядом 1%.",
            "Apple AirPods manager for Windows 11 with hardware noise control, custom EQ, and 1% battery readings.");
        Chip1.Text = T("Эквалайзер iOS 27", "iOS 27 Custom EQ");
        Chip2.Text = "Secure Boot ON";
        Chip3.Text = T("Заряд 1% и ANC", "1% Battery & ANC");

        TxtBtTitle.Text = T("Настройка Bluetooth-адаптера", "Bluetooth Adapter Setup");
        TxtBtSub.Text = T("Подключение управления AirPods без отключения Secure Boot", "AirPods control without disabling Secure Boot");
        TxtBtIntro.Text = T(
            "Aeris использует встроенный драйвер Microsoft WinUSB и подписанный компонент usbip-win2 0.9.8.1 для канала AAP (PSM 0x1001):",
            "Aeris uses Microsoft's built-in WinUSB driver together with signed usbip-win2 0.9.8.1 for the AAP control channel (PSM 0x1001):");
        TxtBtBullet1.Text = T(
            "Secure Boot остаётся включённым; Test Signing Mode никогда не включается.",
            "Secure Boot stays ON; Test Signing Mode is never enabled.");
        TxtBtBullet2.Text = T(
            "Мыши, клавиатуры, колонки и другие Bluetooth-устройства продолжат работать через штатный стек Windows.",
            "Mice, keyboards, speakers, and all other Bluetooth devices keep working via Windows' native Bluetooth stack.");
        TxtBtBullet3.Text = T(
            "Снимок исходного драйвера сохраняется автоматически; Guard и деинсталлятор всегда вернут его обратно.",
            "Your original driver configuration is backed up automatically; the Guard and uninstaller always restore it.");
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

        TxtProgTitle.Text = T("Установка Aeris", "Installing Aeris");
        StageLbl0.Text = T("Файлы", "Files");
        StageLbl1.Text = T("Драйвер", "Driver");
        StageLbl2.Text = T("Служба", "Service");
        StageLbl3.Text = T("Готово", "Done");
        TxtUninstTitle.Text = T("Удаление Aeris", "Uninstall Aeris");
        TxtUninstBody.Text = T(
            "Служба AerisService будет остановлена и удалена, а Bluetooth-адаптер вернётся на штатный драйвер Windows.",
            "AerisService will be stopped and removed, and your Bluetooth adapter will be restored to Windows' native driver.");
        BtnUninstCancel.Content = T("Отмена", "Cancel");
        BtnUninstConfirm.Content = T("Удалить Aeris", "Uninstall Aeris");

        if (_installResult is not null)
            RenderCompletionState(_installResult);

        RefreshNavButtons();
    }

    private async Task StartInstallationAsync()
    {
        _isBusy = true;
        _lastPercentShown = -1;
        BtnClose.IsEnabled = false;
        GoToStep(3);
        _progressSpring.SnapTo(2);
        TxtProgStatus.Text = T("Подготовка…", "Preparing…");

        var opts = new InstallOptions
        {
            InstallDir = string.IsNullOrWhiteSpace(TxtInstallDir.Text) ? SetupEngine.GetDefaultInstallDir() : TxtInstallDir.Text.Trim(),
            CreateDesktopShortcut = ToggleDesktop.IsChecked == true,
            AutoStart = ToggleAutoStart.IsChecked == true,
            IsEnglish = _isEnglish
        };

        var result = await Task.Run(() => SetupEngine.InstallAsync(opts, (pct, _, status) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _progressSpring.SetTarget(pct);
                TxtProgStatus.Text = status;
            });
        }));

        if (result.Success)
        {
            _progressSpring.SetTarget(100);
            TxtProgStatus.Text = T("Готово", "Done");
        }

        _installResult = result;
        _isBusy = false;
        BtnClose.IsEnabled = true;

        await Task.Delay(420);
        RenderCompletionState(result);
        GoToStep(4);

        if (!SpringTicker.ReduceMotion)
        {
            _doneBadgeScale.SnapTo(0.82);
            _doneContentY.SnapTo(14.0);
            _doneBadgeScale.SetTarget(1.0);
            _doneContentY.SetTarget(0.0);
        }
        else
        {
            _doneBadgeScale.SnapTo(1.0);
            _doneContentY.SnapTo(0.0);
        }
    }

    private void RenderCompletionState(InstallResult result)
    {
        if (result.Success)
        {
            var green = (Brush)Application.Current.Resources["SuccessBrush"];
            DoneBadge.BorderBrush = green;
            DoneBadge.Background = new SolidColorBrush(Color.FromArgb(0x24, 0x30, 0xD1, 0x58));
            DoneBadgeIcon.Stroke = green;
            DoneBadgeIcon.Data = (Geometry)Application.Current.Resources["IconCheck"];

            if (result.RestartRequired)
            {
                TxtDoneTitle.Text = T("Установка завершена", "Installation Complete");
                TxtDoneBody.Text = T(
                    "Подписанный драйвер usbip-win2 0.9.8.1 установлен. Перезагрузите компьютер, чтобы активировать службу управления AirPods.",
                    "Signed usbip-win2 0.9.8.1 has been installed. Restart your PC to activate the AirPods control service.");
                BtnFinishPrimary.Content = T("Перезагрузить сейчас", "Restart Now");
                BtnFinishSecondary.Content = T("Позже", "Restart Later");
            }
            else
            {
                TxtDoneTitle.Text = T("Aeris установлен", "Aeris Is Ready");
                TxtDoneBody.Text = T(
                    "Все компоненты и служба Bluetooth настроены. Запустите Aeris, чтобы подключить AirPods.",
                    "All components and the Bluetooth service are ready. Launch Aeris to connect your AirPods.");
                BtnFinishPrimary.Content = T("Запустить Aeris", "Launch Aeris");
                BtnFinishSecondary.Content = T("Закрыть", "Close");
            }
            BtnFinishPrimary.Visibility = Visibility.Visible;
        }
        else
        {
            var red = (Brush)Application.Current.Resources["DangerBrush"];
            DoneBadge.BorderBrush = red;
            DoneBadge.Background = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0x45, 0x3A));
            DoneBadgeIcon.Stroke = red;
            DoneBadgeIcon.Data = (Geometry)Application.Current.Resources["IconClose"];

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

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        Close();
    }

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
            Close();
            return;
        }

        if (_installResult.RestartRequired)
        {
            SetupEngine.InitiateReboot();
            Close();
            return;
        }

        string dir = string.IsNullOrWhiteSpace(TxtInstallDir.Text) ? SetupEngine.GetDefaultInstallDir() : TxtInstallDir.Text.Trim();
        // If Step 0 already played the open-case animation, tell Aeris WelcomeWindow to start from open case (frame 077)
        // so the user doesn't watch the lid open twice in a row!
        string launchArgs = _heroFramePlayer.HasFrames ? "--from-setup" : string.Empty;
        if (!string.IsNullOrWhiteSpace(_explicitFramesDir))
        {
            launchArgs = string.IsNullOrEmpty(launchArgs)
                ? $"--frames-dir \"{_explicitFramesDir}\""
                : $"{launchArgs} --frames-dir \"{_explicitFramesDir}\"";
        }
        SetupEngine.LaunchAerisDeElevated(dir, launchArgs);
        Close();
    }

    private void OnFinishSecondaryClick(object sender, RoutedEventArgs e) => Close();

    private async void OnConfirmUninstallClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        _isBusy = true;
        BtnClose.IsEnabled = false;
        UninstButtons.Visibility = Visibility.Collapsed;
        UninstProgressWrap.Visibility = Visibility.Visible;
        _progressSpring.SnapTo(2);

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

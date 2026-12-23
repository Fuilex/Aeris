using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Aeris.Setup;

public partial class MainWindow : Window
{
    private const int TotalSteps = 5;

    private readonly bool _isUninstallMode;
    private readonly bool _isDocsExport;
    private readonly string? _explicitFramesDir;
    private readonly SetupFramePlayer _heroFramePlayer = new();
    private readonly SpringValue _windowScale = new(0.96, 0.92, 0.24);
    private readonly SpringValue _windowOpacity = new(0.0, 1.0, 0.18);
    private readonly SpringValue _stepProgress = new(0.0, 0.94, 0.30);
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

    public MainWindow(bool isUninstallMode = false, string? explicitFramesDir = null, bool isDocsExport = false)
    {
        InitializeComponent();
        _isUninstallMode = isUninstallMode;
        _isDocsExport = isDocsExport;
        _explicitFramesDir = explicitFramesDir;
        _isEnglish = isDocsExport || !CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);
        _isDark = isDocsExport || !SetupBackdropAndTheme.IsSystemLightTheme();

        _steps = [Step0, Step1, Step2, Step3, Step4];
        _stepX = [Step0X, Step1X, Step2X, Step3X, Step4X];
        _stepScale = [Step0Scale, Step1Scale, Step2Scale, Step3Scale, Step4Scale];
        _dots = [Dot0, Dot1, Dot2, Dot3];

        TxtInstallDir.Text = SetupEngine.GetDefaultInstallDir();

        SetupSprings();

        SpringTicker.AttachPressScale(BtnStep0Start, 0.96);
        SpringTicker.AttachPressScale(BtnStep1Continue, 0.96);
        SpringTicker.AttachPressScale(BtnStep2Install, 0.96);
        SpringTicker.AttachPressScale(BtnBack, 0.95);
        SpringTicker.AttachPressScale(BtnBrowse, 0.96);
        SpringTicker.AttachPressScale(BtnFinishPrimary, 0.96);
        SpringTicker.AttachPressScale(BtnFinishSecondary, 0.95);
        SpringTicker.AttachPressScale(BtnUninstConfirm, 0.96);
        SpringTicker.AttachPressScale(BtnUninstCancel, 0.95);
        SpringTicker.AttachPressScale(BtnLangToggle, 0.93);
        SpringTicker.AttachPressScale(BtnThemeToggle, 0.90);
        SpringTicker.AttachPressScale(BtnClose, 0.90);

        if (_isUninstallMode)
        {
            InstallWizardHost.Visibility = Visibility.Collapsed;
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

            if (!_isUninstallMode && !_isDocsExport)
            {
                bool started = _heroFramePlayer.TryStartOpenSequence(
                    SetupHeroImage,
                    _explicitFramesDir,
                    reduceMotion: SpringTicker.ReduceMotion,
                    blendImage: SetupHeroBlendImage);
                if (started)
                {
                    // Exact 428 x 462 DIP uncropped full-scale AirPods stage matching WelcomeWindow Slide 0!
                    SetupHeroImage.Width = 428;
                    SetupHeroImage.Height = 462;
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
        _windowOpacity.Updated = (o, _) => WindowSurface.Opacity = Math.Clamp(o, 0, 1);

        _stepProgress.Updated = (p, _) => UpdateCarousel(p);
        _stepProgress.Settled = () =>
        {
            for (int i = 0; i < TotalSteps; i++)
            {
                bool active = i == _currentStep;
                _steps[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                _steps[i].Opacity = active ? 1.0 : 0.0;
                _stepScale[i].ScaleX = active ? 1.0 : 0.97;
                _stepScale[i].ScaleY = active ? 1.0 : 0.97;
                _steps[i].IsHitTestVisible = active;
            }
        };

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
            _dotWidths[i] = new SpringValue(i == 0 ? 16.0 : 5.0, 0.86, 0.24)
            {
                Updated = (w, _) => _dots[idx].Width = Math.Max(5.0, w)
            };
        }
    }

    private void ApplyTheme()
    {
        SetupBackdropAndTheme.Apply(this, _isDark);
        BackdropGlowTop.Opacity = _isDark ? 0.18 : 0.10;
        ThemeToggleIcon.Data = (Geometry)Application.Current.Resources[_isDark ? "IconSun" : "IconMoon"];
        UpdateDotBrushes();
        UpdateInstallStageIndicators(Math.Max(0, _lastPercentShown));
    }

    private void UpdateInstallStageIndicators(int percent)
    {
        var activeBrush = (Brush)Application.Current.Resources["HeroCtaBgBrush"];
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
                dots[i].Fill = activeBrush;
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

        bool showFooter = _currentStep is 1 or 2;
        QuietFooterBar.Visibility = showFooter ? Visibility.Visible : Visibility.Collapsed;
        UpdateDotBrushes();

        if (SpringTicker.ReduceMotion)
        {
            _stepProgress.SnapTo(_currentStep);
            for (int i = 0; i < 4; i++)
                _dotWidths[i].SnapTo(i == Math.Min(_currentStep, 3) ? 16.0 : 5.0);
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

        _steps[prev].Visibility = Visibility.Visible;
        _steps[_currentStep].Visibility = Visibility.Visible;

        _stepProgress.SetTarget(_currentStep);
        for (int i = 0; i < 4; i++)
            _dotWidths[i].SetTarget(i == Math.Min(_currentStep, 3) ? 16.0 : 5.0);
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
        var active = new SolidColorBrush(_isDark ? Color.FromArgb(0xE8, 0xF5, 0xF5, 0xF7) : Color.FromArgb(0xCC, 0x16, 0x17, 0x1C));
        var inactive = new SolidColorBrush(_isDark ? Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x28, 0x00, 0x00, 0x00));
        active.Freeze();
        inactive.Freeze();
        int activeIdx = Math.Min(_currentStep, 3);
        for (int i = 0; i < 4; i++)
            _dots[i].Background = i == activeIdx ? active : inactive;
    }

    private void RefreshNavButtons()
    {
        TxtBackLabel.Text = T("Назад", "Back");
        BtnStep0Start.Content = T("Начать установку", "Install Aeris");
        BtnStep1Continue.Content = T("Продолжить", "Continue");
        BtnStep2Install.Content = T("Установить", "Install");
        BtnStep1Continue.IsEnabled = ToggleConsent.IsChecked == true;
    }

    private void RefreshLocalization()
    {
        Title = _isUninstallMode
            ? T("Aeris — Удаление", "Aeris — Uninstall")
            : T("Aeris 3.0 — Установка", "Aeris 3.0 — Setup");
        TxtLangCode.Text = _isEnglish ? "EN" : "RU";

        TxtWelcomeTitle.Text = T("Добро пожаловать в Aeris", "Welcome to Aeris");
        TxtWelcomeSub.Text = T(
            "Управляйте AirPods прямо из Windows.",
            "Control your AirPods right from Windows.");

        TxtBtTitle.Text = T("Настройка Bluetooth", "Bluetooth Setup");
        TxtBtSub.Text = T("Управление AirPods без отключения Secure Boot.", "AirPods control without disabling Secure Boot.");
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
        TxtOptSub.Text = T("Выберите папку и дополнительные параметры запуска.", "Choose install folder and startup preferences.");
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

        await Task.Delay(380);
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
        if (_currentStep == 1 && ToggleConsent.IsChecked != true) return;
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

    private void OnConfirmUninstallClick(object sender, RoutedEventArgs e) => OnConfirmUninstallAsync();

    private async void OnConfirmUninstallAsync()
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

    internal void ExportDocsFrames(string outDir)
    {
        System.IO.Directory.CreateDirectory(outDir);
        SpringTicker.ForceMotionForDocs = true;
        try
        {
        const int outW = 640;
        const int outH = 820;
        const double dt = 1.0 / 30.0;
        const int totalFrames = 90; // 3.0s

        string? openDir = null;
        int openCount = 0;
        string candidateOpen = System.IO.Path.GetFullPath(
            System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "local-assets", "CaseAnimation", "Frames", "Open"));
        if (!System.IO.Directory.Exists(candidateOpen))
            candidateOpen = @"C:\Users\serge\Downloads\Projects\Aeris\local-assets\CaseAnimation\Frames\Open";
        if (System.IO.Directory.Exists(candidateOpen))
        {
            openCount = System.IO.Directory.GetFiles(candidateOpen, "*.png").Length;
            if (openCount > 0) openDir = candidateOpen;
        }

        if (openDir is not null)
        {
            SetupHeroImage.Width = 428;
            SetupHeroImage.Height = 462;
            SetupHeroImage.Margin = new Thickness(0);
            SetupHeroImage.VerticalAlignment = VerticalAlignment.Center;
        }

        ApplyTheme();
        RefreshLocalization();
        _windowScale.SnapTo(1.0);
        _windowOpacity.SnapTo(1.0);
        WindowEnterScale.ScaleX = 1.0;
        WindowEnterScale.ScaleY = 1.0;
        WindowSurface.Opacity = 1.0;
        GoToStep(0);
        _stepProgress.SnapTo(0.0);
        UpdateCarousel(0.0);
        UpdateLayout();

        var captionTypeface = new Typeface(
            new FontFamily("SF Pro Display, Inter, Segoe UI Variable Display, Segoe UI"),
            FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        for (int f = 0; f < totalFrames; f++)
        {
            if (openDir is not null && f < 46)
            {
                double u = f / 45.0;
                // Smooth C1 ease-out matching the native player feel
                double eased = 1.0 - Math.Pow(1.0 - u, 2.2);
                int frameNum = Math.Clamp((int)Math.Round(eased * (openCount - 1)), 0, openCount - 1);
                string frameFile = System.IO.Path.Combine(openDir, $"{frameNum:D3}.png");
                if (System.IO.File.Exists(frameFile))
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(frameFile);
                    bmp.EndInit();
                    bmp.Freeze();
                    SetupHeroImage.Source = bmp;
                }
            }

            if (f == 46) GoToStep(1);
            if (f == 58) GoToStep(3);
            if (f is >= 60 and <= 78)
            {
                double u = (f - 60) / 18.0;
                double pct = u * u * (3.0 - 2.0 * u) * 100.0;
                _progressSpring.SetTarget(pct);
                TxtProgStatus.Text = pct < 35
                    ? "Extracting Aeris runtime…"
                    : pct < 70
                        ? "Installing Bluetooth service…"
                        : pct < 96
                            ? "Configuring Secure Boot safe drivers…"
                            : "Finishing setup…";
            }
            if (f == 80)
            {
                _installResult = new InstallResult(true, false, null);
                TxtDoneTitle.Text = "Aeris Is Ready";
                TxtDoneBody.Text = "Open Aeris from the Start Menu or system tray.";
                BtnFinishPrimary.Content = "Launch Aeris";
                BtnFinishSecondary.Content = "Close";
                GoToStep(4);
                _doneBadgeScale.SnapTo(0.84);
                _doneBadgeScale.SetTarget(1.0);
                _doneContentY.SnapTo(14.0);
                _doneContentY.SetTarget(0.0);
            }

            SpringTicker.StepManualForDocs(dt * 0.5);
            SpringTicker.StepManualForDocs(dt * 0.5);
            UpdateLayout();

            double wDip = WindowSurface.ActualWidth > 10 ? WindowSurface.ActualWidth : Width;
            double hDip = WindowSurface.ActualHeight > 10 ? WindowSurface.ActualHeight : Height;
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                Math.Max(64, (int)Math.Round(wDip * 2.0)),
                Math.Max(64, (int)Math.Round(hDip * 2.0)),
                192.0, 192.0, PixelFormats.Pbgra32);
            rtb.Render(WindowSurface);
            rtb.Freeze();

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                // Studio dark background matching DocsShowcaseExporter
                var bg = new RadialGradientBrush(Color.FromRgb(0x1B, 0x1E, 0x29), Color.FromRgb(0x0D, 0x0E, 0x12))
                {
                    Center = new Point(0.5, 0.36),
                    GradientOrigin = new Point(0.5, 0.36),
                    RadiusX = 0.78,
                    RadiusY = 0.78
                };
                dc.DrawRectangle(bg, null, new Rect(0, 0, outW, outH));

                double cardW = 486.0;
                double cardH = cardW * (hDip / wDip);
                if (cardH > 690.0) { cardH = 690.0; cardW = cardH * (wDip / hDip); }
                double cardX = (outW - cardW) * 0.5;
                double cardY = (742.0 - cardH) * 0.5 + 14.0;
                var rect = new Rect(cardX, cardY, cardW, cardH);

                // Soft elevation shadow
                for (int i = 3; i >= 1; i--)
                {
                    double pad = i * 5.0;
                    byte alpha = (byte)(i == 1 ? 0x3A : i == 2 ? 0x20 : 0x10);
                    dc.DrawRoundedRectangle(
                        new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0)),
                        null,
                        new Rect(rect.X - pad * 0.5, rect.Y + i * 3.0, rect.Width + pad, rect.Height + pad * 0.6),
                        16, 16);
                }

                dc.PushClip(new RectangleGeometry(rect, 14, 14));
                dc.DrawImage(rtb, rect);
                dc.Pop();
                dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), 0.9), rect, 14, 14);

                const string caption = "Studio Installer & Secure Boot Safe Setup";
                var ft = new FormattedText(
                    caption,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    captionTypeface,
                    13.5,
                    new SolidColorBrush(Color.FromRgb(0xE8, 0xEA, 0xF0)),
                    1.0);
                double pillW = ft.Width + 28.0;
                double pillH = 28.0;
                double pillX = (outW - pillW) * 0.5;
                double pillY = 766.0;
                dc.DrawRoundedRectangle(
                    new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
                    new Pen(new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)), 0.8),
                    new Rect(pillX, pillY, pillW, pillH), 14, 14);
                dc.DrawText(ft, new Point(pillX + 14.0, pillY + (pillH - ft.Height) * 0.5));
            }

            var finalBmp = new System.Windows.Media.Imaging.RenderTargetBitmap(outW, outH, 96.0, 96.0, PixelFormats.Pbgra32);
            finalBmp.Render(dv);
            finalBmp.Freeze();

            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(finalBmp));
            using var fs = System.IO.File.Create(System.IO.Path.Combine(outDir, $"frame_{f:D4}.png"));
            enc.Save(fs);
        }
        }
        finally
        {
            SpringTicker.ForceMotionForDocs = false;
        }
    }
}

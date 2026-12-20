using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Aeris.Setup;

public partial class MainWindow : Window
{
    private const int TotalSteps = 5;

    private readonly bool _isUninstallMode;
    private readonly SpringValue _stepProgress = new(0.0, 0.88, 0.36);
    private readonly SpringValue _backOpacity = new(0.0, 1.0, 0.20);
    private readonly SpringValue _progressSpring = new(0.0, 0.92, 0.36);
    private readonly SpringValue _doneBadgeScale = new(0.6, 0.64, 0.42);
    private readonly SpringValue _doneBurstProgress = new(0.0, 1.0, 0.72);
    private readonly SpringValue[] _dotWidths = new SpringValue[4];
    private readonly SpringValue[] _phaseSlideSprings = new SpringValue[5];

    private readonly Grid[] _steps;
    private readonly TranslateTransform[] _stepX;
    private readonly ScaleTransform[] _stepScale;
    private readonly Border[] _dots;
    private readonly StackPanel[] _phaseRows;
    private readonly Ellipse[] _phaseDots;
    private readonly Path[] _phaseChecks;
    private readonly TranslateTransform[] _phaseSlides;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimeSpan _lastAmbientRenderTime = TimeSpan.MinValue;

    private bool _isEnglish;
    private bool _isDark;
    private int _currentStep;
    private int _activePhase = -1;
    private bool _isBusy;
    private bool _ambientHooked;
    private double _orbitOuterDeg;
    private double _orbitInnerDeg;
    private double _lastAmbientSec;
    private double _lastProgressValue;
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
        _phaseChecks = [PhaseCheck0, PhaseCheck1, PhaseCheck2, PhaseCheck3, PhaseCheck4];
        _phaseSlides = [PhaseSlide0, PhaseSlide1, PhaseSlide2, PhaseSlide3, PhaseSlide4];

        TxtInstallDir.Text = SetupEngine.GetDefaultInstallDir();

        SetupSprings();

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
            UpdateCarousel(0.0);
            StartAmbient();
        };
        Closed += (_, _) => StopAmbient();
    }

    private string T(string ru, string en) => _isEnglish ? en : ru;

    private void SetupSprings()
    {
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
            _lastProgressValue = clamped;

            double trackW = ProgressTrack.ActualWidth > 20 ? ProgressTrack.ActualWidth : 512;
            ProgressFill.Width = Math.Max(12, trackW * (clamped / 100.0));
            TxtProgPercent.Text = $"{(int)Math.Round(clamped)}%";
            DrawRadialProgressArc(clamped);

            if (_isUninstallMode)
            {
                double uTrackW = UninstTrack.ActualWidth > 20 ? UninstTrack.ActualWidth : 420;
                UninstFill.Width = Math.Max(10, uTrackW * (clamped / 100.0));
            }
        };

        _doneBadgeScale.Updated = (s, _) => { DoneBadgeScale.ScaleX = s; DoneBadgeScale.ScaleY = s; };

        _doneBurstProgress.Updated = (p, _) =>
        {
            double t = Math.Clamp(p, 0, 1);
            double s1 = 0.85 + t * 0.85;
            DoneBurstScale1.ScaleX = s1;
            DoneBurstScale1.ScaleY = s1;
            DoneBurstRing1.Opacity = Math.Max(0, (1.0 - t) * 0.85);

            double t2 = Math.Clamp((t - 0.14) / 0.86, 0, 1);
            double s2 = 0.85 + t2 * 1.05;
            DoneBurstScale2.ScaleX = s2;
            DoneBurstScale2.ScaleY = s2;
            DoneBurstRing2.Opacity = t2 > 0 ? Math.Max(0, (1.0 - t2) * 0.65) : 0;
        };

        for (int i = 0; i < 4; i++)
        {
            int idx = i;
            _dotWidths[i] = new SpringValue(i == 0 ? 24.0 : 7.0, 0.78, 0.28)
            {
                Updated = (w, _) => _dots[idx].Width = Math.Max(7.0, w)
            };
        }

        for (int i = 0; i < 5; i++)
        {
            int idx = i;
            _phaseSlideSprings[i] = new SpringValue(0.0, 0.80, 0.30)
            {
                Updated = (x, _) => _phaseSlides[idx].X = x
            };
        }
    }

    private void DrawRadialProgressArc(double percent)
    {
        const double cx = 78.0;
        const double cy = 78.0;
        const double radius = 56.0;

        double clamped = Math.Clamp(percent, 0, 100);
        if (clamped <= 0.4)
        {
            RadialProgressArc.Data = null;
            RadialProgressSpark.Opacity = 0;
            return;
        }

        double angleDeg = clamped >= 99.9 ? 359.92 : (clamped / 100.0) * 360.0;
        double startRad = -Math.PI / 2.0;
        double endRad = startRad + (angleDeg * Math.PI / 180.0);

        Point startPt = new(cx + radius * Math.Cos(startRad), cy + radius * Math.Sin(startRad));
        Point endPt = new(cx + radius * Math.Cos(endRad), cy + radius * Math.Sin(endRad));

        var fig = new PathFigure { StartPoint = startPt, IsClosed = false };
        fig.Segments.Add(new ArcSegment
        {
            Point = endPt,
            Size = new Size(radius, radius),
            IsLargeArc = angleDeg > 180.0,
            SweepDirection = SweepDirection.Clockwise
        });

        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        geo.Freeze();
        RadialProgressArc.Data = geo;

        Canvas.SetLeft(RadialProgressSpark, endPt.X - (RadialProgressSpark.Width / 2.0));
        Canvas.SetTop(RadialProgressSpark, endPt.Y - (RadialProgressSpark.Height / 2.0));
        RadialProgressSpark.Opacity = clamped >= 99.9 ? 0.0 : 0.95;
    }

    private void ApplyTheme()
    {
        SetupBackdropAndTheme.Apply(this, _isDark);
        Orb1.Opacity = _isDark ? 0.54 : 0.24;
        Orb2.Opacity = _isDark ? 0.46 : 0.20;
        Orb3.Opacity = _isDark ? 0.32 : 0.14;
        BtnThemeToggle.Content = _isDark ? "☀" : "☾";
        UpdateDotBrushes();
    }

    private void StartAmbient()
    {
        if (_ambientHooked) return;
        _ambientHooked = true;
        _lastAmbientRenderTime = TimeSpan.MinValue;
        _lastAmbientSec = _clock.Elapsed.TotalSeconds;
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

        if (e is RenderingEventArgs rea)
        {
            if (rea.RenderingTime == _lastAmbientRenderTime)
                return;
            _lastAmbientRenderTime = rea.RenderingTime;
        }

        double t = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(t - _lastAmbientSec, 0.0, 0.05);
        _lastAmbientSec = t;

        // Pure Sapphire Blue ambient flowing orbs
        Orb1Move.X = Math.Sin(t * 0.48) * 86.0;
        Orb1Move.Y = Math.Cos(t * 0.36) * 58.0;
        double s1 = 1.0 + Math.Sin(t * 0.44) * 0.14;
        Orb1Scale.ScaleX = s1;
        Orb1Scale.ScaleY = s1;

        Orb2Move.X = Math.Cos(t * 0.42) * 80.0;
        Orb2Move.Y = Math.Sin(t * 0.52) * 66.0;
        double s2 = 1.0 + Math.Cos(t * 0.38) * 0.13;
        Orb2Scale.ScaleX = s2;
        Orb2Scale.ScaleY = s2;

        Orb3Move.X = Math.Sin(t * 0.35 + 1.0) * 100.0;
        Orb3Move.Y = Math.Sin(t * 0.68) * 56.0;
        double s3 = 1.0 + Math.Sin(t * 0.55) * 0.16;
        Orb3Scale.ScaleX = s3;
        Orb3Scale.ScaleY = s3;

        if (_currentStep == 0 && !_isUninstallMode)
        {
            HeroFloat.Y = Math.Sin(t * 1.45) * 6.0;
            double b = 1.0 + Math.Sin(t * 1.45 - 0.5) * 0.016;
            HeroBreath.ScaleX = b;
            HeroBreath.ScaleY = b;
        }
        else if (_currentStep == 3)
        {
            // Kinetic orbital rings accelerate smoothly while progress rises
            double speedBoost = 1.0 + (_lastProgressValue / 100.0) * 0.75;
            _orbitOuterDeg = (_orbitOuterDeg + dt * 96.0 * speedBoost) % 360.0;
            _orbitInnerDeg = (_orbitInnerDeg - dt * 148.0 * speedBoost) % 360.0;
            OrbitOuterAngle.Angle = _orbitOuterDeg;
            OrbitInnerAngle.Angle = _orbitInnerDeg;

            // Dual phase-shifted sonar wave ripples radiating from core
            double p1 = (t * 0.58) % 1.0;
            double p2 = (t * 0.58 + 0.5) % 1.0;

            RippleScale1.ScaleX = 0.68 + p1 * 0.92;
            RippleScale1.ScaleY = 0.68 + p1 * 0.92;
            RippleRing1.Opacity = Math.Sin(p1 * Math.PI) * (1.0 - p1) * 0.85;

            RippleScale2.ScaleX = 0.68 + p2 * 0.92;
            RippleScale2.ScaleY = 0.68 + p2 * 0.92;
            RippleRing2.Opacity = Math.Sin(p2 * Math.PI) * (1.0 - p2) * 0.75;

            // Core logo levitation + subtle harmonic pulse
            double p = 1.0 + Math.Sin(t * 2.8) * 0.042;
            InstallIconPulse.ScaleX = p;
            InstallIconPulse.ScaleY = p;
            InstallIconFloat.Y = Math.Sin(t * 2.1) * 2.6;

            // Continuous liquid specular shimmer sweeping across the progress fill
            double barW = Math.Max(140.0, ProgressFill.Width);
            double sweepPhase = (t * 0.95) % 1.0;
            ProgressShimmerX.X = -115.0 + sweepPhase * (barW + 135.0);

            // Pulse active checklist dot softly
            if (_activePhase >= 0 && _activePhase < _phaseDots.Length)
            {
                _phaseDots[_activePhase].Opacity = 0.62 + 0.38 * (0.5 + 0.5 * Math.Sin(t * 5.2));
            }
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
            : T("Aeris 2.3 — Установка", "Aeris 2.3 — Setup");
        BtnLangToggle.Content = _isEnglish ? "RU" : "EN";

        TxtWelcomeBadge.Text = T("УСТАНОВЩИК AERIS 2.3 • WINDOWS 11 X64", "AERIS 2.3 SETUP • WINDOWS 11 X64");
        TxtWelcomeTitle.Text = T("Добро пожаловать в Aeris", "Welcome to Aeris");
        TxtWelcomeSub.Text = T(
            "Управление Apple AirPods для Windows 11 с аппаратным шумоподавлением, эквалайзером и точным зарядом 1%.",
            "Apple AirPods manager for Windows 11 with hardware noise control, custom EQ, and 1% battery readings.");
        Chip1.Text = T("Эквалайзер iOS 27", "iOS 27 Custom EQ");
        Chip2.Text = "Secure Boot ON";
        Chip3.Text = T("Заряд 1% и ANC", "1% Battery & ANC");

        TxtBtTitle.Text = T("Настройка Bluetooth-адаптера", "Bluetooth Adapter Setup");
        TxtBtSub.Text = T("Безопасное подключение управления AirPods без отключения Secure Boot", "AirPods control without disabling Secure Boot");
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
        _activePhase = activePhase;
        var success = (Brush)Application.Current.Resources["SuccessBrush"];
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var track = (Brush)Application.Current.Resources["TrackBrush"];

        for (int i = 0; i < _phaseRows.Length; i++)
        {
            if (i < activePhase)
            {
                _phaseRows[i].Opacity = 0.95;
                _phaseDots[i].Fill = success;
                _phaseDots[i].Opacity = 1.0;
                _phaseChecks[i].Visibility = Visibility.Visible;
                _phaseSlideSprings[i].SetTarget(0.0);
            }
            else if (i == activePhase)
            {
                _phaseRows[i].Opacity = 1.0;
                _phaseDots[i].Fill = accent;
                _phaseDots[i].Opacity = 1.0;
                _phaseChecks[i].Visibility = Visibility.Collapsed;
                _phaseSlideSprings[i].SetTarget(5.0);
            }
            else
            {
                _phaseRows[i].Opacity = 0.42;
                _phaseDots[i].Fill = track;
                _phaseDots[i].Opacity = 1.0;
                _phaseChecks[i].Visibility = Visibility.Collapsed;
                _phaseSlideSprings[i].SetTarget(0.0);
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

        if (result.Success)
        {
            _progressSpring.SetTarget(100);
            UpdatePhaseChecklist(5);
        }

        _installResult = result;
        _isBusy = false;
        BtnClose.IsEnabled = true;

        await Task.Delay(480);
        RenderCompletionState(result);
        GoToStep(4);

        if (!SpringTicker.ReduceMotion)
        {
            _doneBadgeScale.SnapTo(0.48);
            _doneBadgeScale.SetTarget(1.0);
            _doneBurstProgress.SnapTo(0.0);
            _doneBurstProgress.SetTarget(1.0);
        }
        else
        {
            _doneBadgeScale.SnapTo(1.0);
            DoneBurstRing1.Opacity = 0;
            DoneBurstRing2.Opacity = 0;
        }
    }

    private void RenderCompletionState(InstallResult result)
    {
        if (result.Success)
        {
            var green = (Brush)Application.Current.Resources["SuccessBrush"];
            DoneBadge.BorderBrush = green;
            DoneBadge.Background = new SolidColorBrush(Color.FromArgb(0x2A, 0x30, 0xD1, 0x58));
            DoneBadgeIcon.Stroke = green;
            DoneBadgeIcon.Data = (Geometry)Application.Current.Resources["IconCheck"];
            DoneBurstRing1.Stroke = green;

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
            DoneBadge.Background = new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0x45, 0x3A));
            DoneBadgeIcon.Stroke = red;
            DoneBadgeIcon.Data = (Geometry)Application.Current.Resources["IconClose"];
            DoneBurstRing1.Stroke = red;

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
        StopAmbient();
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
            StopAmbient();
            Close();
            return;
        }

        if (_installResult.RestartRequired)
        {
            SetupEngine.InitiateReboot();
            StopAmbient();
            Close();
            return;
        }

        string dir = string.IsNullOrWhiteSpace(TxtInstallDir.Text) ? SetupEngine.GetDefaultInstallDir() : TxtInstallDir.Text.Trim();
        SetupEngine.LaunchAerisDeElevated(dir);
        StopAmbient();
        Close();
    }

    private void OnFinishSecondaryClick(object sender, RoutedEventArgs e)
    {
        StopAmbient();
        Close();
    }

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

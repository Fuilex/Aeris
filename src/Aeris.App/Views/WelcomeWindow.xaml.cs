using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aeris.App.DesignSystem;
using Aeris.App.Interop;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.Core.Models;
using Aeris.Windows.Services;

namespace Aeris.App.Views;

public partial class WelcomeWindow : Window
{
    private const int TotalSteps = 4;

    private readonly AirPodsManager _manager;
    private readonly Action _onCompleted;

    // GPU-composited real-time springs (60–240 Hz)
    private readonly SpringValue _rootScale = new(0.93, 0.86, 0.38);
    private readonly SpringValue _rootY = new(22.0, 0.88, 0.38);
    private readonly SpringValue _rootOpacity = new(0.0, 1.0, 0.24);
    private readonly SpringValue _slideProgress = new(0.0, 0.88, 0.38);
    private readonly SpringValue _backOpacity = new(0.0, 1.0, 0.20);
    private readonly SpringValue[] _dotWidths = new SpringValue[TotalSteps];
    private readonly SpringValue[] _featCardY = new SpringValue[3];
    private readonly SpringValue[] _featCardOpacity = new SpringValue[3];

    private readonly Grid[] _slides;
    private readonly TranslateTransform[] _slideX;
    private readonly ScaleTransform[] _slideScale;
    private readonly Border[] _dots;
    private readonly Border[] _featCards;
    private readonly TranslateTransform[] _featTransforms;

    private readonly DispatcherTimer _demoModeTimer;
    private readonly DispatcherTimer _ambientTimer;
    private readonly Stopwatch _ambientClock = Stopwatch.StartNew();

    private int _currentStep;
    private int _demoModeIndex;
    private bool _userInteractedWithModeBar;
    private bool _isClosingAnimated;
    private bool _isUpdatingUi;

    private static readonly ListeningMode[] DemoModes =
    [
        ListeningMode.Off,
        ListeningMode.Transparency,
        ListeningMode.Adaptive,
        ListeningMode.NoiseCancellation
    ];

    public WelcomeWindow(AirPodsManager manager, Action onCompleted)
    {
        InitializeComponent();
        _manager = manager;
        _onCompleted = onCompleted;

        _slides = [Slide0, Slide1, Slide2, Slide3];
        _slideX = [Slide0X, Slide1X, Slide2X, Slide3X];
        _slideScale = [Slide0Scale, Slide1Scale, Slide2Scale, Slide3Scale];
        _dots = [Dot0, Dot1, Dot2, Dot3];
        _featCards = [FeatCard1, FeatCard2, FeatCard3];
        _featTransforms = [FeatCard1Y, FeatCard2Y, FeatCard3Y];

        PreviewModeBar.SetAssetManager(_manager.AssetManager);
        PreviewModeBar.ModeClicked += async (_, mode) =>
        {
            _userInteractedWithModeBar = true;
            _demoModeIndex = Array.IndexOf(DemoModes, mode);
            if (_demoModeIndex < 0) _demoModeIndex = 0;
            PreviewModeBar.Configure(DemoModes, mode, isInteractive: true);
            if (_manager.CurrentState.IsConnected)
            {
                await _manager.SetListeningModeAsync(mode);
            }
        };

        _ambientTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Background, OnAmbientTick, Dispatcher);
        _ambientTimer.Stop();

        _demoModeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
        _demoModeTimer.Tick += (_, _) =>
        {
            if (_currentStep != 1 || _userInteractedWithModeBar || SpringScheduler.ShouldReduceMotion)
                return;
            _demoModeIndex = (_demoModeIndex + 1) % DemoModes.Length;
            PreviewModeBar.Configure(DemoModes, DemoModes[_demoModeIndex], isInteractive: true);
        };

        SetupSprings();
        LoadVisualAssets();

        SpringInteraction.AttachPressScale(BtnNext, 0.96);
        SpringInteraction.AttachPressScale(BtnBack, 0.96);
        SpringInteraction.AttachPressScale(BtnSkip, 0.95);
        SpringInteraction.AttachPressScale(BtnClose, 0.90);

        _manager.StateChanged += OnManagerStateChanged;
        SourceInitialized += (_, _) => ApplyThemeAndBackdrop();
        Loaded += (_, _) =>
        {
            ApplyThemeAndBackdrop();
            RefreshLocalizedText();
            SyncQuickPreferenceToggles();
            var startMode = _manager.CurrentState.IsConnected && _manager.CurrentState.EffectiveListeningMode.HasValue
                ? _manager.CurrentState.EffectiveListeningMode.Value
                : ListeningMode.NoiseCancellation;
            _demoModeIndex = Math.Max(0, Array.IndexOf(DemoModes, startMode));
            PreviewModeBar.Configure(DemoModes, startMode, isInteractive: true);
            UpdateCarouselTransforms(0.0);
            StartAmbientMotion();
            AnimateEnter();
        };
        Closed += (_, _) =>
        {
            _manager.StateChanged -= OnManagerStateChanged;
            CleanupHooks();
        };
    }

    private void OnManagerStateChanged(object? sender, AirPodsDeviceState state)
    {
        if (!state.IsConnected || !state.EffectiveListeningMode.HasValue)
            return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_currentStep == 1)
            {
                _userInteractedWithModeBar = true;
                PreviewModeBar.Configure(DemoModes, state.EffectiveListeningMode.Value, isInteractive: true);
            }
        });
    }

    private void SetupSprings()
    {
        _rootScale.Updated = (v, _) => { RootScale.ScaleX = v; RootScale.ScaleY = v; };
        _rootY.Updated = (v, _) => RootTranslate.Y = v;
        _rootOpacity.Updated = (v, _) => WindowSurface.Opacity = Math.Clamp(v, 0, 1);
        _rootOpacity.Settled = () =>
        {
            if (_isClosingAnimated && _rootOpacity.Target == 0)
            {
                Close();
                _onCompleted();
            }
        };

        _backOpacity.Updated = (v, _) =>
        {
            double clamped = Math.Clamp(v, 0, 1);
            BtnBack.Opacity = clamped;
            BtnBack.IsHitTestVisible = clamped > 0.25;
        };

        _slideProgress.Updated = (p, _) => UpdateCarouselTransforms(p);

        for (int i = 0; i < TotalSteps; i++)
        {
            int idx = i;
            _dotWidths[i] = new SpringValue(i == 0 ? 24.0 : 7.0, 0.78, 0.28)
            {
                Updated = (w, _) => _dots[idx].Width = Math.Max(7.0, w)
            };
        }

        for (int i = 0; i < 3; i++)
        {
            int idx = i;
            _featCardY[i] = new SpringValue(0, 0.84, 0.36)
            {
                Updated = (y, _) => _featTransforms[idx].Y = y
            };
            _featCardOpacity[i] = new SpringValue(1, 1.0, 0.28)
            {
                Updated = (o, _) => _featCards[idx].Opacity = Math.Clamp(o, 0, 1)
            };
        }
    }

    private void LoadVisualAssets()
    {
        string? iconPng = _manager.AssetManager.GetAppIconPngPath();
        if (!string.IsNullOrEmpty(iconPng) && File.Exists(iconPng))
        {
            var iconBmp = LoadBitmap(iconPng, 256);
            TopAppIcon.Source = iconBmp;
            ReadyAppIcon.Source = iconBmp;
        }

        string? heroPath = _manager.AssetManager.GetHeroImagePath(AirPodsModel.AirPodsPro2UsbC, AirPodsColor.White);
        if (!string.IsNullOrEmpty(heroPath) && File.Exists(heroPath))
        {
            WelcomeHeroImage.Source = LoadBitmap(heroPath, 512);
        }

        string? noisePath = _manager.AssetManager.GetNoiseTexturePath();
        if (!string.IsNullOrEmpty(noisePath) && File.Exists(noisePath))
        {
            NoiseOverlay.Fill = new ImageBrush(LoadBitmap(noisePath, 256))
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 256, 256),
                ViewportUnits = BrushMappingMode.Absolute
            };
        }
    }

    private static BitmapImage LoadBitmap(string path, int decodeWidth)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(path, UriKind.Absolute);
        bmp.DecodePixelWidth = decodeWidth;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void ApplyThemeAndBackdrop()
    {
        bool isDark = ThemeService.ResolveIsDark(_manager.Settings.Theme);
        bool isClear = ThemeService.ResolveGlassLookIsClear(_manager.Settings.GlassLook);
        bool useAcrylic = _manager.Settings.EnableTransparency && SystemAppearanceReader.IsSystemTransparencyEnabled();
        SpringScheduler.ReduceMotionOverride = _manager.Settings.ReduceMotion;

        ThemeService.Apply(
            _manager.Settings.Theme,
            _manager.Settings.EnableTransparency,
            _manager.Settings.GlassOpacity,
            _manager.Settings.BackgroundTintHex,
            _manager.Settings.AccentColorHex,
            _manager.Settings.BackgroundStyle,
            _manager.Settings.GlassLook);
        WindowBackdropHelper.ApplyWindows11Acrylic(this, isDark, useAcrylic, isClear, _manager.Settings.GlassOpacity);
        NoiseOverlay.Visibility = Visibility.Collapsed;

        var palette = ThemeService.GetAuraPalette(
            _manager.Settings.BackgroundStyle,
            _manager.Settings.AccentColorHex,
            isDark);

        if (palette.ShowOrbs)
        {
            AmbientCanvas.Visibility = Visibility.Visible;
            OrbPrimary.Fill = CreateWelcomeOrbBrush(palette.Orb1, isDark ? (byte)0x88 : (byte)0x38);
            OrbSecondary.Fill = CreateWelcomeOrbBrush(palette.Orb2, isDark ? (byte)0x70 : (byte)0x2C);
            OrbPrimary.Opacity = isDark ? 0.56 : 0.34;
            OrbSecondary.Opacity = isDark ? 0.44 : 0.26;
        }
        else
        {
            AmbientCanvas.Visibility = Visibility.Collapsed;
        }

        PreviewModeBar.RefreshTheme();
        UpdateDotBrushes();
        UpdateQuickSelectorHighlights();
        RebuildWelcomeStylePicker();
    }

    private static RadialGradientBrush CreateWelcomeOrbBrush(Color color, byte centerAlpha)
    {
        var brush = new RadialGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(centerAlpha, color.R, color.G, color.B), 0.0),
            new(Color.FromArgb((byte)(centerAlpha / 3), color.R, color.G, color.B), 0.52),
            new(Color.FromArgb(0x00, color.R, color.G, color.B), 1.0)
        });
        brush.Freeze();
        return brush;
    }

    private void RebuildWelcomeStylePicker()
    {
        if (WelcomeBgStyleGrid is null) return;
        WelcomeBgStyleGrid.Children.Clear();

        var s = _manager.Settings;
        var loc = Loc.Current;
        bool isDark = ThemeService.ResolveIsDark(s.Theme);
        string activeStyle = string.IsNullOrWhiteSpace(s.BackgroundStyle)
            ? ThemeService.StyleObsidian
            : s.BackgroundStyle.Trim().ToLowerInvariant();
        string curAccent = string.IsNullOrWhiteSpace(s.AccentColorHex) ? "#0A84FF" : s.AccentColorHex;
        Color accentCol = ThemeService.TryParseHexColor(curAccent, out Color ac) ? ac : Color.FromRgb(0x0A, 0x84, 0xFF);

        foreach (var preset in StyleView.BackgroundStylePresets)
        {
            bool selected = string.Equals(activeStyle, preset.Key, StringComparison.OrdinalIgnoreCase);
            var palette = ThemeService.GetAuraPalette(preset.Key, curAccent, isDark);
            var card = StyleView.CreateGalleryCard(
                preset.Key,
                palette,
                accentCol,
                isDark,
                preset.Label(loc),
                selected,
                () =>
                {
                    _manager.Settings.BackgroundStyle = preset.Key;
                    _manager.Settings.BackgroundTintHex = string.Empty;
                    if (string.Equals(preset.Key, ThemeService.StylePureGlass, StringComparison.OrdinalIgnoreCase))
                        _manager.Settings.EnableTransparency = true;
                    _manager.SaveSettings();
                    ApplyThemeAndBackdrop();
                },
                cardHeight: 46);
            card.Margin = new Thickness(3, 0, 3, 0);
            WelcomeBgStyleGrid.Children.Add(card);
        }
    }

    private void AnimateEnter()
    {
        if (SpringScheduler.ShouldReduceMotion)
        {
            _rootScale.SnapTo(1.0);
            _rootY.SnapTo(0.0);
            _rootOpacity.SnapTo(1.0);
            UpdateCarouselTransforms(0.0);
            return;
        }

        _rootScale.SnapTo(0.92);
        _rootY.SnapTo(24.0);
        _rootOpacity.SnapTo(0.0);

        _rootScale.SetTarget(1.0);
        _rootY.SetTarget(0.0);
        _rootOpacity.SetTarget(1.0);
    }

    private void AnimateExitAndFinish()
    {
        if (_isClosingAnimated) return;
        _isClosingAnimated = true;

        _manager.Settings.HasCompletedOnboarding = true;
        _manager.SaveSettings();
        CleanupHooks();

        if (SpringScheduler.ShouldReduceMotion)
        {
            Close();
            _onCompleted();
            return;
        }

        _rootScale.Configure(0.96, 0.22);
        _rootY.Configure(0.96, 0.22);
        _rootOpacity.Configure(1.0, 0.18);
        _rootScale.SetTarget(0.94);
        _rootY.SetTarget(16.0);
        _rootOpacity.SetTarget(0.0);
    }

    private void StartAmbientMotion()
    {
        if (!_ambientTimer.IsEnabled)
            _ambientTimer.Start();
        _demoModeTimer.Start();
    }

    private void CleanupHooks()
    {
        _demoModeTimer.Stop();
        _ambientTimer.Stop();
    }

    private void OnAmbientTick(object? sender, EventArgs e)
    {
        if (SpringScheduler.ShouldReduceMotion) return;

        double t = _ambientClock.Elapsed.TotalSeconds;

        // Subtle organic Liquid Glass orb drift
        OrbPrimaryMove.X = Math.Sin(t * 0.45) * 34.0;
        OrbPrimaryMove.Y = Math.Cos(t * 0.35) * 18.0;

        OrbSecondaryMove.X = Math.Cos(t * 0.40) * 28.0;
        OrbSecondaryMove.Y = Math.Sin(t * 0.50) * 20.0;

        // Delicate levitation & breathing on Welcome AirPods hero
        if (_currentStep == 0)
        {
            HeroFloatY.Y = Math.Sin(t * 1.45) * 5.0;
            double breath = 1.0 + Math.Sin(t * 1.45 - 0.5) * 0.014;
            HeroBreathScale.ScaleX = breath;
            HeroBreathScale.ScaleY = breath;
        }
    }

    public void JumpToStep(int step) => GoToStep(step);

    private void GoToStep(int targetStep)
    {
        int clamped = Math.Clamp(targetStep, 0, TotalSteps - 1);
        if (clamped == _currentStep) return;

        _currentStep = clamped;
        RefreshNavControls();

        if (SpringScheduler.ShouldReduceMotion)
        {
            _slideProgress.SnapTo(_currentStep);
            _backOpacity.SnapTo(_currentStep > 0 ? 1.0 : 0.0);
            for (int i = 0; i < TotalSteps; i++)
                _dotWidths[i].SnapTo(i == _currentStep ? 24.0 : 7.0);
        }
        else
        {
            _slideProgress.SetTarget(_currentStep);
            _backOpacity.SetTarget(_currentStep > 0 ? 1.0 : 0.0);
            for (int i = 0; i < TotalSteps; i++)
                _dotWidths[i].SetTarget(i == _currentStep ? 24.0 : 7.0);

            if (_currentStep == 2)
                TriggerFeatureCardsStagger();
        }

        if (_currentStep == 1)
        {
            var initialMode = _manager.CurrentState.IsConnected && _manager.CurrentState.EffectiveListeningMode.HasValue
                ? _manager.CurrentState.EffectiveListeningMode.Value
                : DemoModes[_demoModeIndex];
            _demoModeIndex = Array.IndexOf(DemoModes, initialMode);
            if (_demoModeIndex < 0) _demoModeIndex = 0;
            PreviewModeBar.Configure(DemoModes, initialMode, isInteractive: true);
        }

        UpdateDotBrushes();
    }

    private void TriggerFeatureCardsStagger()
    {
        for (int i = 0; i < 3; i++)
        {
            _featCardY[i].SnapTo(22.0 + i * 8.0);
            _featCardOpacity[i].SnapTo(0.0);
        }

        Dispatcher.BeginInvoke(async () =>
        {
            for (int i = 0; i < 3; i++)
            {
                if (_currentStep != 2) return;
                _featCardY[i].SetTarget(0.0);
                _featCardOpacity[i].SetTarget(1.0);
                await Task.Delay(75);
            }
        });
    }

    private void UpdateCarouselTransforms(double progress)
    {
        double width = ActualWidth > 200 ? ActualWidth : Width;
        for (int i = 0; i < TotalSteps; i++)
        {
            double delta = i - progress; // 0 when active, -1 when left, +1 when right
            double absDelta = Math.Abs(delta);

            _slideX[i].X = delta * (width * 0.92);
            double scale = Math.Clamp(1.0 - absDelta * 0.06, 0.90, 1.0);
            _slideScale[i].ScaleX = scale;
            _slideScale[i].ScaleY = scale;

            double opacity = Math.Clamp(1.0 - absDelta * 1.25, 0.0, 1.0);
            _slides[i].Opacity = opacity;
            _slides[i].IsHitTestVisible = absDelta < 0.25;
        }
    }

    private void UpdateDotBrushes()
    {
        var activeBrush = (Brush)Application.Current.Resources["AccentBrush"];
        var inactiveBrush = (Brush)Application.Current.Resources["RingTrackBrush"];
        for (int i = 0; i < TotalSteps; i++)
        {
            _dots[i].Background = i == _currentStep ? activeBrush : inactiveBrush;
        }
    }

    private void RefreshNavControls()
    {
        var loc = Loc.Current;
        BtnBack.Content = loc.Back;
        BtnSkip.Content = loc.WelcomeSkip;
        BtnNext.Content = _currentStep == TotalSteps - 1 ? loc.WelcomeStart : loc.WelcomeNext;
    }

    private void RefreshLocalizedText()
    {
        var loc = Loc.Current;
        loc.Language = _manager.Settings.Language;

        Title = $"Aeris — {loc.WelcomeStep1Title}";
        TxtStep1Badge.Text = loc.WelcomeStep1Badge;
        TxtStep1Title.Text = loc.WelcomeStep1Title;
        TxtStep1Body.Text = loc.WelcomeStep1Body;

        BtnThemeSys.Content = loc.ThemeSystem;
        BtnThemeDark.Content = loc.ThemeDark;
        BtnThemeLight.Content = loc.ThemeLight;

        TxtStep2Title.Text = loc.WelcomeStep2Title;
        TxtStep2Body.Text = loc.WelcomeStep2Body;
        TxtStep2Hint.Text = loc.WelcomeStep2InteractiveHint;
        TxtStep2Pill1.Text = loc.WelcomeStep2Pill1;
        TxtStep2Pill2.Text = loc.WelcomeStep2Pill2;
        TxtStep2Pill3.Text = loc.WelcomeStep2Pill3;

        TxtStep3Title.Text = loc.WelcomeStep3Title;
        TxtStep3Body.Text = loc.WelcomeStep3Body;
        TxtFeat1Title.Text = loc.WelcomeFeat1Title;
        TxtFeat1Desc.Text = loc.WelcomeFeat1Desc;
        TxtFeat2Title.Text = loc.WelcomeFeat2Title;
        TxtFeat2Desc.Text = loc.WelcomeFeat2Desc;
        TxtFeat3Title.Text = loc.WelcomeFeat3Title;
        TxtFeat3Desc.Text = loc.WelcomeFeat3Desc;

        TxtStep4Title.Text = loc.WelcomeStep4Title;
        TxtStep4Body.Text = loc.WelcomeStep4Body;
        LblQuickAutoStart.Text = loc.LaunchWithWindows;
        LblQuickStartMin.Text = loc.StartMinimized;
        LblQuickPopup.Text = loc.ConnectionPopupLabel;

        PreviewModeBar.RefreshLocalization();
        RefreshNavControls();
        UpdateQuickSelectorHighlights();
        RebuildWelcomeStylePicker();
    }

    private void SyncQuickPreferenceToggles()
    {
        _isUpdatingUi = true;
        try
        {
            ToggleQuickAutoStart.IsChecked = _manager.Settings.AutoStart;
            ToggleQuickStartMin.IsChecked = _manager.Settings.StartMinimized;
            ToggleQuickPopup.IsChecked = _manager.Settings.ShowConnectionPopup;
        }
        finally
        {
            _isUpdatingUi = false;
        }
    }

    private void UpdateQuickSelectorHighlights()
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var muted = (Brush)Application.Current.Resources["SurfaceMutedBrush"];
        var primaryText = (Brush)Application.Current.Resources["PrimaryTextBrush"];
        var white = Brushes.White;

        void StylePill(Button btn, bool active)
        {
            btn.Background = active ? accent : muted;
            btn.Foreground = active ? white : primaryText;
        }

        bool isEn = _manager.Settings.Language == "en";
        StylePill(BtnLangRu, !isEn);
        StylePill(BtnLangEn, isEn);

        StylePill(BtnThemeSys, _manager.Settings.Theme == AppThemePreference.System);
        StylePill(BtnThemeDark, _manager.Settings.Theme == AppThemePreference.Dark);
        StylePill(BtnThemeLight, _manager.Settings.Theme == AppThemePreference.Light);
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnQuickLangRu(object sender, RoutedEventArgs e)
    {
        _manager.Settings.Language = "ru";
        _manager.SaveSettings();
        RefreshLocalizedText();
    }

    private void OnQuickLangEn(object sender, RoutedEventArgs e)
    {
        _manager.Settings.Language = "en";
        _manager.SaveSettings();
        RefreshLocalizedText();
    }

    private void OnQuickThemeSystem(object sender, RoutedEventArgs e)
    {
        _manager.Settings.Theme = AppThemePreference.System;
        _manager.SaveSettings();
        ApplyThemeAndBackdrop();
    }

    private void OnQuickThemeDark(object sender, RoutedEventArgs e)
    {
        _manager.Settings.Theme = AppThemePreference.Dark;
        _manager.SaveSettings();
        ApplyThemeAndBackdrop();
    }

    private void OnQuickThemeLight(object sender, RoutedEventArgs e)
    {
        _manager.Settings.Theme = AppThemePreference.Light;
        _manager.SaveSettings();
        ApplyThemeAndBackdrop();
    }

    private void OnQuickPrefChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        _manager.Settings.AutoStart = ToggleQuickAutoStart.IsChecked == true;
        _manager.Settings.StartMinimized = ToggleQuickStartMin.IsChecked == true;
        _manager.Settings.ShowConnectionPopup = ToggleQuickPopup.IsChecked == true;
        AutoStartService.SetEnabled(_manager.Settings.AutoStart, _manager.Settings.StartMinimized);
        _manager.SaveSettings();
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (_currentStep < TotalSteps - 1)
            GoToStep(_currentStep + 1);
        else
            AnimateExitAndFinish();
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => GoToStep(_currentStep - 1);
    private void OnSkipClick(object sender, RoutedEventArgs e) => AnimateExitAndFinish();

    private void OnDot0Click(object sender, MouseButtonEventArgs e) => GoToStep(0);
    private void OnDot1Click(object sender, MouseButtonEventArgs e) => GoToStep(1);
    private void OnDot2Click(object sender, MouseButtonEventArgs e) => GoToStep(2);
    private void OnDot3Click(object sender, MouseButtonEventArgs e) => GoToStep(3);

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Right:
            case Key.Enter:
                OnNextClick(sender, e);
                e.Handled = true;
                break;
            case Key.Left:
                if (_currentStep > 0) OnBackClick(sender, e);
                e.Handled = true;
                break;
            case Key.Escape:
                OnSkipClick(sender, e);
                e.Handled = true;
                break;
        }
    }
}

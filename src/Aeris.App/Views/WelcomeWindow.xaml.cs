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
    private const double SegmentWidth = 92.0;

    private readonly AirPodsManager _manager;
    private readonly Action _onCompleted;

    // Native 60–240 Hz spring physics
    private readonly SpringValue _rootScale = new(0.95, 0.88, 0.34);
    private readonly SpringValue _rootY = new(18.0, 0.90, 0.34);
    private readonly SpringValue _rootOpacity = new(0.0, 1.0, 0.22);
    private readonly SpringValue _slideProgress = new(0.0, 0.88, 0.36);
    private readonly SpringValue _backOpacity = new(0.0, 1.0, 0.20);
    private readonly SpringValue _themeSegmentX = new(0.0, 0.86, 0.24);
    private readonly SpringValue[] _dotWidths = new SpringValue[TotalSteps];
    private readonly SpringValue[] _featRowY = new SpringValue[4];
    private readonly SpringValue[] _featRowOpacity = new SpringValue[4];

    private readonly Grid[] _slides;
    private readonly TranslateTransform[] _slideX;
    private readonly ScaleTransform[] _slideScale;
    private readonly Border[] _dots;
    private readonly Grid[] _featRows;
    private readonly TranslateTransform[] _featTransforms;

    private readonly DispatcherTimer _demoModeTimer;
    private readonly Stopwatch _ambientClock = Stopwatch.StartNew();

    private int _currentStep;
    private int _demoModeIndex;
    private bool _userInteractedWithModeBar;
    private bool _isClosingAnimated;
    private bool _isUpdatingUi;
    private bool _ambientLoopHooked;
    private bool _hasAnimatedOrbs;
    private bool _hasInitializedThemePill;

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
        _featRows = [FeatRow0, FeatRow1, FeatRow2, FeatRow3];
        _featTransforms = [FeatRow0Y, FeatRow1Y, FeatRow2Y, FeatRow3Y];

        PreviewModeBar.SetAssetManager(_manager.AssetManager);
        PreviewModeBar.ModeClicked += async (_, mode) =>
        {
            _userInteractedWithModeBar = true;
            _demoModeIndex = Array.IndexOf(DemoModes, mode);
            if (_demoModeIndex < 0) _demoModeIndex = 0;
            PreviewModeBar.Configure(DemoModes, mode, isInteractive: true);
            UpdateActiveModeDescription(mode);
            if (_manager.CurrentState.IsConnected)
            {
                await _manager.SetListeningModeAsync(mode);
            }
        };

        _demoModeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2400) };
        _demoModeTimer.Tick += (_, _) =>
        {
            if (_currentStep != 1 || _userInteractedWithModeBar || SpringScheduler.ShouldReduceMotion)
                return;
            _demoModeIndex = (_demoModeIndex + 1) % DemoModes.Length;
            var mode = DemoModes[_demoModeIndex];
            PreviewModeBar.Configure(DemoModes, mode, isInteractive: true);
            UpdateActiveModeDescription(mode);
        };

        SetupSprings();
        LoadVisualAssets();

        SpringInteraction.AttachPressScale(BtnNext, 0.96);
        SpringInteraction.AttachPressScale(BtnBack, 0.96);
        SpringInteraction.AttachPressScale(BtnLangToggle, 0.94);
        SpringInteraction.AttachPressScale(BtnSkip, 0.94);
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
            UpdateActiveModeDescription(startMode);
            UpdateCarouselTransforms(0.0);
            UpdateAmbientLoopState();
            _demoModeTimer.Start();
            AnimateEnter();
        };
        Closed += (_, _) =>
        {
            _manager.StateChanged -= OnManagerStateChanged;
            WindowBackdropHelper.ClearBackdropCache(this);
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
                var mode = state.EffectiveListeningMode.Value;
                PreviewModeBar.Configure(DemoModes, mode, isInteractive: true);
                UpdateActiveModeDescription(mode);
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

        _themeSegmentX.Updated = (x, _) => ThemeSegmentX.X = x;
        _slideProgress.Updated = (p, _) => UpdateCarouselTransforms(p);

        for (int i = 0; i < TotalSteps; i++)
        {
            int idx = i;
            _dotWidths[i] = new SpringValue(i == 0 ? 22.0 : 6.0, 0.80, 0.26)
            {
                Updated = (w, _) => _dots[idx].Width = Math.Max(6.0, w)
            };
        }

        for (int i = 0; i < 4; i++)
        {
            int idx = i;
            _featRowY[i] = new SpringValue(0, 0.86, 0.34)
            {
                Updated = (y, _) => _featTransforms[idx].Y = y
            };
            _featRowOpacity[i] = new SpringValue(1, 1.0, 0.26)
            {
                Updated = (o, _) => _featRows[idx].Opacity = Math.Clamp(o, 0, 1)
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

        var palette = ThemeService.GetAuraPalette(
            _manager.Settings.BackgroundStyle,
            _manager.Settings.AccentColorHex,
            isDark);

        _hasAnimatedOrbs = palette.ShowOrbs;
        if (palette.ShowOrbs)
        {
            AmbientCanvas.Visibility = Visibility.Visible;
            OrbPrimary.Fill = CreateWelcomeOrbBrush(palette.Orb1, isDark ? (byte)0x76 : (byte)0x32);
            OrbSecondary.Fill = CreateWelcomeOrbBrush(palette.Orb2, isDark ? (byte)0x5E : (byte)0x26);
            OrbPrimary.Opacity = isDark ? 0.50 : 0.30;
            OrbSecondary.Opacity = isDark ? 0.38 : 0.22;
        }
        else
        {
            AmbientCanvas.Visibility = Visibility.Collapsed;
        }

        StudioSpotlight.Opacity = isDark ? (useAcrylic ? 0.08 : 0.14) : 0.05;

        bool isPureGlass = string.Equals(
            (_manager.Settings.BackgroundStyle ?? ThemeService.StyleObsidian).Trim(),
            ThemeService.StylePureGlass,
            StringComparison.OrdinalIgnoreCase);
        WelcomeGlassLookRow.Visibility = isPureGlass ? Visibility.Visible : Visibility.Collapsed;

        PreviewModeBar.RefreshTheme();
        UpdateDotBrushes();
        UpdateQuickSelectorHighlights(snapThemePill: !_hasInitializedThemePill);
        _hasInitializedThemePill = true;
        RebuildWelcomeStylePicker();
        UpdateAmbientLoopState();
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
                    bool pickedGlass = string.Equals(preset.Key, ThemeService.StylePureGlass, StringComparison.OrdinalIgnoreCase);
                    _manager.Settings.EnableTransparency = pickedGlass;
                    _manager.SaveSettings();
                    ApplyThemeAndBackdrop();
                },
                cardHeight: 40);
            card.Margin = new Thickness(4, 3, 4, 3);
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

        _rootScale.SnapTo(0.95);
        _rootY.SnapTo(18.0);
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

        _rootScale.Configure(0.96, 0.20);
        _rootY.Configure(0.96, 0.20);
        _rootOpacity.Configure(1.0, 0.16);
        _rootScale.SetTarget(0.96);
        _rootY.SetTarget(12.0);
        _rootOpacity.SetTarget(0.0);
    }

    private void UpdateAmbientLoopState()
    {
        bool shouldRun = !_isClosingAnimated &&
                         !SpringScheduler.ShouldReduceMotion &&
                         (_currentStep == 0 || _hasAnimatedOrbs);
        if (shouldRun && !_ambientLoopHooked)
        {
            _ambientLoopHooked = true;
            CompositionTarget.Rendering += OnAmbientRendering;
        }
        else if (!shouldRun && _ambientLoopHooked)
        {
            _ambientLoopHooked = false;
            CompositionTarget.Rendering -= OnAmbientRendering;
        }
    }

    private void CleanupHooks()
    {
        _demoModeTimer.Stop();
        if (_ambientLoopHooked)
        {
            _ambientLoopHooked = false;
            CompositionTarget.Rendering -= OnAmbientRendering;
        }
    }

    private void OnAmbientRendering(object? sender, EventArgs e)
    {
        if (SpringScheduler.ShouldReduceMotion) return;

        double t = _ambientClock.Elapsed.TotalSeconds;

        if (_hasAnimatedOrbs)
        {
            OrbPrimaryMove.X = Math.Sin(t * 0.45) * 34.0;
            OrbPrimaryMove.Y = Math.Cos(t * 0.35) * 18.0;
            OrbSecondaryMove.X = Math.Cos(t * 0.40) * 28.0;
            OrbSecondaryMove.Y = Math.Sin(t * 0.50) * 20.0;
        }

        if (_currentStep == 0)
        {
            HeroFloatY.Y = Math.Sin(t * 1.40) * 4.0;
            double breath = 1.0 + Math.Sin(t * 1.40 - 0.5) * 0.011;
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
        UpdateAmbientLoopState();

        if (SpringScheduler.ShouldReduceMotion)
        {
            _slideProgress.SnapTo(_currentStep);
            _backOpacity.SnapTo(_currentStep > 0 ? 1.0 : 0.0);
            for (int i = 0; i < TotalSteps; i++)
                _dotWidths[i].SnapTo(i == _currentStep ? 22.0 : 6.0);
        }
        else
        {
            _slideProgress.SetTarget(_currentStep);
            _backOpacity.SetTarget(_currentStep > 0 ? 1.0 : 0.0);
            for (int i = 0; i < TotalSteps; i++)
                _dotWidths[i].SetTarget(i == _currentStep ? 22.0 : 6.0);

            if (_currentStep == 2)
                TriggerFeatureRowsStagger();
        }

        if (_currentStep == 1)
        {
            var initialMode = _manager.CurrentState.IsConnected && _manager.CurrentState.EffectiveListeningMode.HasValue
                ? _manager.CurrentState.EffectiveListeningMode.Value
                : DemoModes[_demoModeIndex];
            _demoModeIndex = Array.IndexOf(DemoModes, initialMode);
            if (_demoModeIndex < 0) _demoModeIndex = 0;
            PreviewModeBar.Configure(DemoModes, initialMode, isInteractive: true);
            UpdateActiveModeDescription(initialMode);
        }

        UpdateDotBrushes();
    }

    private void TriggerFeatureRowsStagger()
    {
        for (int i = 0; i < 4; i++)
        {
            _featRowY[i].SnapTo(18.0 + i * 6.0);
            _featRowOpacity[i].SnapTo(0.0);
        }

        Dispatcher.BeginInvoke(async () =>
        {
            for (int i = 0; i < 4; i++)
            {
                if (_currentStep != 2) return;
                _featRowY[i].SetTarget(0.0);
                _featRowOpacity[i].SetTarget(1.0);
                await Task.Delay(55);
            }
        });
    }

    private void UpdateCarouselTransforms(double progress)
    {
        double width = ActualWidth > 200 ? ActualWidth : Width;
        for (int i = 0; i < TotalSteps; i++)
        {
            double delta = i - progress;
            double absDelta = Math.Abs(delta);

            _slideX[i].X = delta * (width * 0.92);
            double scale = Math.Clamp(1.0 - absDelta * 0.05, 0.92, 1.0);
            _slideScale[i].ScaleX = scale;
            _slideScale[i].ScaleY = scale;

            double opacity = Math.Clamp(1.0 - absDelta * 1.25, 0.0, 1.0);
            _slides[i].Opacity = opacity;
            _slides[i].IsHitTestVisible = absDelta < 0.25;
        }
    }

    private void UpdateActiveModeDescription(ListeningMode mode)
    {
        var loc = Loc.Current;
        TxtActiveModeDesc.Text = mode switch
        {
            ListeningMode.Off => loc.WelcomeModeDescOff,
            ListeningMode.Transparency => loc.WelcomeModeDescTransparency,
            ListeningMode.Adaptive => loc.WelcomeModeDescAdaptive,
            ListeningMode.NoiseCancellation => loc.WelcomeModeDescAnc,
            _ => loc.WelcomeModeDescAnc
        };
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
        TxtLangCode.Text = _manager.Settings.Language == "en" ? "EN" : "RU";

        TxtStep1Title.Text = loc.WelcomeStep1Title;
        TxtStep1Body.Text = loc.WelcomeStep1Body;

        BtnThemeSys.Content = loc.ThemeSystem;
        BtnThemeDark.Content = loc.ThemeDark;
        BtnThemeLight.Content = loc.ThemeLight;
        BtnGlassClear.Content = loc.GlassLookClear;
        BtnGlassTinted.Content = loc.GlassLookTinted;

        TxtStep2Title.Text = loc.WelcomeStep2Title;
        TxtStep2Body.Text = loc.WelcomeStep2Body;
        TxtStep2Hint.Text = loc.WelcomeStep2InteractiveHint;
        TxtStep2Pill1.Text = loc.WelcomeStep2Pill1;
        TxtStep2Pill1Sub.Text = loc.WelcomeStep2Pill1Sub;
        TxtStep2Pill2.Text = loc.WelcomeStep2Pill2;
        TxtStep2Pill2Sub.Text = loc.WelcomeStep2Pill2Sub;
        TxtStep2Pill3.Text = loc.WelcomeStep2Pill3;
        TxtStep2Pill3Sub.Text = loc.WelcomeStep2Pill3Sub;

        TxtStep3Title.Text = loc.WelcomeStep3Title;
        TxtStep3Body.Text = loc.WelcomeStep3Body;
        TxtFeatEqTitle.Text = loc.WelcomeFeatEqTitle;
        TxtFeatEqDesc.Text = loc.WelcomeFeatEqDesc;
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

        UpdateActiveModeDescription(DemoModes[Math.Clamp(_demoModeIndex, 0, DemoModes.Length - 1)]);
        PreviewModeBar.RefreshLocalization();
        RefreshNavControls();
        UpdateQuickSelectorHighlights(snapThemePill: true);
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

    private void UpdateQuickSelectorHighlights(bool snapThemePill = false)
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var secondary = (Brush)Application.Current.Resources["SecondaryTextBrush"];

        int idx = _manager.Settings.Theme switch
        {
            AppThemePreference.System => 0,
            AppThemePreference.Dark => 1,
            _ => 2
        };

        double targetX = idx * SegmentWidth;
        if (snapThemePill || SpringScheduler.ShouldReduceMotion)
            _themeSegmentX.SnapTo(targetX);
        else
            _themeSegmentX.SetTarget(targetX);

        void StyleSeg(Button btn, bool active)
        {
            btn.Foreground = active ? Brushes.White : secondary;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
        }

        StyleSeg(BtnThemeSys, idx == 0);
        StyleSeg(BtnThemeDark, idx == 1);
        StyleSeg(BtnThemeLight, idx == 2);

        bool isClear = ThemeService.ResolveGlassLookIsClear(_manager.Settings.GlassLook);
        BtnGlassClear.Background = isClear ? accent : Brushes.Transparent;
        BtnGlassClear.Foreground = isClear ? Brushes.White : secondary;
        BtnGlassClear.FontWeight = isClear ? FontWeights.SemiBold : FontWeights.Medium;

        BtnGlassTinted.Background = !isClear ? accent : Brushes.Transparent;
        BtnGlassTinted.Foreground = !isClear ? Brushes.White : secondary;
        BtnGlassTinted.FontWeight = !isClear ? FontWeights.SemiBold : FontWeights.Medium;
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnLangToggleClick(object sender, RoutedEventArgs e)
    {
        _manager.Settings.Language = _manager.Settings.Language == "en" ? "ru" : "en";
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

    private void OnWelcomeGlassClear(object sender, RoutedEventArgs e)
    {
        _manager.Settings.GlassLook = "clear";
        _manager.Settings.EnableTransparency = true;
        _manager.SaveSettings();
        ApplyThemeAndBackdrop();
    }

    private void OnWelcomeGlassTinted(object sender, RoutedEventArgs e)
    {
        _manager.Settings.GlassLook = "tinted";
        _manager.Settings.EnableTransparency = true;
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

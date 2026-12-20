using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aeris.App.DesignSystem;
using Aeris.App.Interop;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.Core.Models;
using Aeris.Core.Services;
using Aeris.Windows.Services;

namespace Aeris.App;

public partial class MainWindow : Window
{
    private readonly AirPodsManager _manager;
    private readonly Func<TrayAnchorRect?> _anchorProvider;
    private readonly Action _showPopupAction;
    private readonly Action? _showWelcomeAction;

    // GPU-composited real-time springs (zero layout thrashing at 60-240Hz)
    private readonly SpringValue _heroScale = new(1.0, 0.88, 0.28);
    private readonly SpringValue _heroOpacity = new(1.0, 1.0, 0.20);
    private readonly SpringValue _navProgress = new(0.0, 0.96, 0.28); // 0 = Main, 1 = Settings
    private readonly SpringValue _styleNavProgress = new(0.0, 0.96, 0.28); // 0 = Settings, 1 = Style
    private readonly SpringValue _eqNavProgress = new(0.0, 0.96, 0.28); // 0 = Main, 1 = Equalizer

    private static readonly BitmapCache SlideCache = new(1.0);

    private bool _isSettingsOpen;
    private bool _isStyleOpen;
    private bool _isEqualizerOpen;
    private bool _eqOpenedFromSettings;
    private bool _isSlideInFlight;
    private bool _allowRealClose;
    private bool _isUpdatingUi;
    private string? _loadedHeroPath;
    private AirPodsModel _lastRenderedModel = AirPodsModel.Unknown;
    private CancellationTokenSource? _toastCts;

    // Smooth GPU-composited ambient aura animation driven at Background priority (never competes with input/scroll!)
    private readonly Stopwatch _auraClock = Stopwatch.StartNew();
    private readonly DispatcherTimer _auraTimer;

    public MainWindow(
        AirPodsManager manager,
        Func<TrayAnchorRect?> anchorProvider,
        Action showPopupAction,
        Action? showWelcomeAction = null)
    {
        InitializeComponent();
        _manager = manager;
        _anchorProvider = anchorProvider;
        _showPopupAction = showPopupAction;
        _showWelcomeAction = showWelcomeAction;

        ModeBar.SetAssetManager(_manager.AssetManager);
        RingSingle.SetRingSize(72, 42, 5.4);

        SetupNoiseTexture();
        SetupSprings();
        SetupDemoModeIfEnabled();

        SpringInteraction.AttachPressScale(SettingsButton, 0.90);
        SpringInteraction.AttachPressScale(CloseButton, 0.90);
        SpringInteraction.AttachPressScale(BtnConnectPrimary, 0.97);
        SpringInteraction.AttachPressScale(BtnOpenBtSettings, 0.97);

        ModeBar.ModeClicked += OnModeClicked;
        VolumeSlider.VolumeChangedByUser += (_, vol) => _manager.SetVolume(vol);
        VolumeSlider.MuteToggleRequested += (_, _) => _manager.ToggleMute();

        SettingsPanel.Bind(_manager);
        SettingsPanel.BackRequested += (_, _) => NavigateToSettings(false);
        SettingsPanel.StyleRequested += (_, _) => NavigateToStyle(true);
        SettingsPanel.LanguageChanged += (_, _) =>
        {
            StylePanel.RefreshUI();
            RenderDeviceState(_manager.CurrentState);
        };
        SettingsPanel.EqualizerRequested += (_, _) => NavigateToEqualizer(true, fromSettings: true);
        SettingsPanel.ReplayWelcomeRequested += (_, _) =>
        {
            NavigateToSettings(false);
            _showWelcomeAction?.Invoke();
        };

        StylePanel.Bind(_manager);
        StylePanel.BackRequested += (_, _) => NavigateToStyle(false);
        StylePanel.AppearanceChanged += (_, _) =>
        {
            ApplyCurrentThemeAndBackdrop();
            SettingsPanel.RefreshUI();
        };

        EqualizerPanel.Bind(_manager);
        EqualizerPanel.BackRequested += (_, _) => NavigateToEqualizer(false);

        _manager.StateChanged += (_, state) => Dispatcher.BeginInvoke(() => RenderDeviceState(state));
        _manager.VolumeChanged += (_, vol) => Dispatcher.BeginInvoke(() => VolumeSlider.SetState(vol.Level, vol.IsMuted, vol.IsAvailable));
        _manager.StatusMessageRequested += (_, msg) => Dispatcher.BeginInvoke(() => ShowInlineFeedback(msg));

        SourceInitialized += (_, _) => ApplyCurrentThemeAndBackdrop();
        Loaded += (_, _) =>
        {
            ApplyCurrentThemeAndBackdrop();
            RenderDeviceState(_manager.CurrentState);
            var v = _manager.CurrentVolume;
            VolumeSlider.SetState(v.Level, v.IsMuted, v.IsAvailable);
        };
        _auraTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Background, OnAuraTick, Dispatcher);
        _auraTimer.Stop();

        Closing += OnWindowClosing;
        Closed += (_, _) =>
        {
            SetAuraAnimationRunning(false);
            WindowBackdropHelper.ClearBackdropCache(this);
        };
    }

    public void SetAllowRealClose() => _allowRealClose = true;

    public void HideDemoChromeForPreview()
    {
        DemoBadge.Visibility = Visibility.Collapsed;
        DemoToolbar.Visibility = Visibility.Collapsed;
        Height = 748;
    }

    public void ApplyCurrentThemeAndBackdrop()
    {
        bool isDark = ThemeService.ResolveIsDark(_manager.Settings.Theme);
        bool useAcrylic = _manager.Settings.EnableTransparency && SystemAppearanceReader.IsSystemTransparencyEnabled();
        SpringScheduler.ReduceMotionOverride = _manager.Settings.ReduceMotion;

        ThemeService.Apply(
            _manager.Settings.Theme,
            _manager.Settings.EnableTransparency,
            _manager.Settings.BlurIntensity,
            _manager.Settings.BackgroundTintHex,
            _manager.Settings.AccentColorHex,
            _manager.Settings.BackgroundStyle);
        WindowBackdropHelper.ApplyWindows11Acrylic(this, isDark, useAcrylic);
        UpdateAmbientAura(isDark, useAcrylic);
        ModeBar.RefreshTheme();
        VolumeSlider.RefreshTheme();
        EqualizerPanel.RefreshTheme();
        RenderDeviceState(_manager.CurrentState);
    }

    private void UpdateAmbientAura(bool isDark, bool useAcrylic)
    {
        var palette = ThemeService.GetAuraPalette(
            _manager.Settings.BackgroundStyle,
            _manager.Settings.AccentColorHex,
            isDark);

        if (!palette.ShowOrbs)
        {
            AmbientAuraCanvas.Visibility = Visibility.Collapsed;
            NoiseOverlay.Visibility = useAcrylic ? Visibility.Visible : Visibility.Collapsed;
            SetAuraAnimationRunning(false);
            return;
        }

        // Disable full-window tiled noise texture while luminous aura is shown so WPF skips extra alpha pass
        NoiseOverlay.Visibility = Visibility.Collapsed;

        byte c1Center = isDark ? (byte)0x8C : (byte)0x38;
        byte c1Mid = isDark ? (byte)0x38 : (byte)0x16;
        byte c2Center = isDark ? (byte)0x7A : (byte)0x30;
        byte c2Mid = isDark ? (byte)0x2E : (byte)0x12;
        byte c3Center = isDark ? (byte)0x5C : (byte)0x22;
        byte c3Mid = isDark ? (byte)0x20 : (byte)0x0C;

        Color orb3Color = Color.FromRgb(
            (byte)Math.Min(255, (palette.Orb1.R + palette.Orb2.R) / 2 + 24),
            (byte)Math.Min(255, (palette.Orb1.G + palette.Orb2.G) / 2 + 24),
            (byte)Math.Min(255, (palette.Orb1.B + palette.Orb2.B) / 2 + 24));

        AuraOrb1.Fill = CreateAuraOrbBrush(palette.Orb1, c1Center, c1Mid);
        AuraOrb2.Fill = CreateAuraOrbBrush(palette.Orb2, c2Center, c2Mid);
        AuraOrb3.Fill = CreateAuraOrbBrush(orb3Color, c3Center, c3Mid);
        AmbientAuraCanvas.Visibility = Visibility.Visible;

        bool shouldAnimate = IsVisible
            && _manager.Settings.AnimatedBackground
            && !SpringScheduler.ShouldReduceMotion;
        SetAuraAnimationRunning(shouldAnimate);

        if (!shouldAnimate)
        {
            AuraOrb1Move.X = 24;
            AuraOrb1Move.Y = 18;
            AuraOrb1Scale.ScaleX = 1.0;
            AuraOrb1Scale.ScaleY = 1.0;

            AuraOrb2Move.X = -20;
            AuraOrb2Move.Y = -18;
            AuraOrb2Scale.ScaleX = 1.0;
            AuraOrb2Scale.ScaleY = 1.0;

            AuraOrb3Move.X = 0;
            AuraOrb3Move.Y = 0;
            AuraOrb3Scale.ScaleX = 1.0;
            AuraOrb3Scale.ScaleY = 1.0;
        }
    }

    private static RadialGradientBrush CreateAuraOrbBrush(Color color, byte centerAlpha, byte midAlpha)
    {
        var brush = new RadialGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(centerAlpha, color.R, color.G, color.B), 0.0),
            new(Color.FromArgb(midAlpha, color.R, color.G, color.B), 0.46),
            new(Color.FromArgb(0x00, color.R, color.G, color.B), 1.0)
        });
        brush.Freeze();
        return brush;
    }

    private void SetAuraAnimationRunning(bool run)
    {
        if (run && !_auraTimer.IsEnabled)
        {
            _auraTimer.Start();
        }
        else if (!run && _auraTimer.IsEnabled)
        {
            _auraTimer.Stop();
        }
    }

    private void OnAuraTick(object? sender, EventArgs e)
    {
        // Pause background aura while navigation slide transitions run so slides get 100% of DWM frame budget
        if (_isSlideInFlight || !IsVisible)
            return;

        double t = _auraClock.Elapsed.TotalSeconds;

        // Smooth, clearly visible flowing Sapphire / Aura light drift + gentle breathing
        AuraOrb1Move.X = Math.Sin(t * 0.52) * 96.0 + 26.0;
        AuraOrb1Move.Y = Math.Cos(t * 0.39) * 76.0 + 18.0;
        double s1 = 1.0 + Math.Sin(t * 0.46) * 0.14;
        AuraOrb1Scale.ScaleX = s1;
        AuraOrb1Scale.ScaleY = s1;

        AuraOrb2Move.X = Math.Cos(t * 0.45) * 92.0 - 22.0;
        AuraOrb2Move.Y = Math.Sin(t * 0.56) * 86.0 - 16.0;
        double s2 = 1.0 + Math.Cos(t * 0.41) * 0.13;
        AuraOrb2Scale.ScaleX = s2;
        AuraOrb2Scale.ScaleY = s2;

        AuraOrb3Move.X = Math.Sin(t * 0.36 + 1.1) * 112.0;
        AuraOrb3Move.Y = Math.Sin(t * 0.72) * 74.0;
        double s3 = 1.0 + Math.Sin(t * 0.58 + 0.7) * 0.18;
        AuraOrb3Scale.ScaleX = s3;
        AuraOrb3Scale.ScaleY = s3;
    }

    public void ShowFromTrayAnimated()
    {
        new WindowInteropHelper(this).EnsureHandle();
        WindowBackdropHelper.PositionAnchoredToTray(this, _anchorProvider(), 12);

        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        ApplyCurrentThemeAndBackdrop();
        WindowBackdropHelper.PositionAnchoredToTray(this, _anchorProvider(), 12);
        WindowBackdropHelper.DismissTrayOverflowAndActivate(this);
        Activate();
    }

    public void HideToTrayAnimated()
    {
        SetAuraAnimationRunning(false);
        if (!IsVisible) return;
        Hide();
    }

    public void ToggleFromTray()
    {
        if (IsVisible)
            HideToTrayAnimated();
        else
            ShowFromTrayAnimated();
    }

    public void OpenSettingsDirectly()
    {
        ShowFromTrayAnimated();
        NavigateToSettings(true);
    }

    public void OpenStyleDirectly()
    {
        ShowFromTrayAnimated();
        if (!_isSettingsOpen)
        {
            _isSettingsOpen = true;
            _navProgress.SnapTo(1.0);
            MainViewContainer.Visibility = Visibility.Collapsed;
            SettingsContainer.Visibility = Visibility.Visible;
        }
        NavigateToStyle(true);
    }

    public void NavigateToSettings(bool open)
    {
        _isSettingsOpen = open;
        if (open)
        {
            SettingsPanel.RefreshUI();
            SettingsContainer.Visibility = Visibility.Visible;
        }
        else
        {
            MainViewContainer.Visibility = Visibility.Visible;
        }

        if (SpringScheduler.ShouldReduceMotion)
        {
            _navProgress.SnapTo(open ? 1.0 : 0.0);
            SettingsContainer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            MainViewContainer.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        // GPU-cache layers only during slide transition so frame rate stays locked
        _isSlideInFlight = true;
        MainViewContainer.CacheMode = SlideCache;
        SettingsContainer.CacheMode = SlideCache;
        _navProgress.SetTarget(open ? 1.0 : 0.0);
    }

    public void NavigateToStyle(bool open)
    {
        _isStyleOpen = open;
        if (open)
        {
            StylePanel.RefreshUI();
            StyleContainer.Visibility = Visibility.Visible;
        }
        else
        {
            SettingsPanel.RefreshUI();
            SettingsContainer.Visibility = Visibility.Visible;
        }

        if (SpringScheduler.ShouldReduceMotion)
        {
            _styleNavProgress.SnapTo(open ? 1.0 : 0.0);
            StyleContainer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            SettingsContainer.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        _isSlideInFlight = true;
        SettingsContainer.CacheMode = SlideCache;
        StyleContainer.CacheMode = SlideCache;
        _styleNavProgress.SetTarget(open ? 1.0 : 0.0);
    }

    public void NavigateToEqualizer(bool open, bool fromSettings = false)
    {
        _isEqualizerOpen = open;
        if (open)
        {
            _eqOpenedFromSettings = fromSettings;
            if (fromSettings)
            {
                _isSettingsOpen = false;
                _navProgress.SnapTo(0.0);
                SettingsContainer.Visibility = Visibility.Collapsed;
                MainViewContainer.Visibility = Visibility.Visible;
            }
            EqualizerContainer.Visibility = Visibility.Visible;
            EqualizerPanel.SetActive(true);
        }
        else
        {
            EqualizerPanel.SetActive(false);
            MainViewContainer.Visibility = Visibility.Visible;
        }

        if (SpringScheduler.ShouldReduceMotion)
        {
            _eqNavProgress.SnapTo(open ? 1.0 : 0.0);
            EqualizerContainer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            MainViewContainer.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            if (!open && _eqOpenedFromSettings)
            {
                _eqOpenedFromSettings = false;
                NavigateToSettings(true);
            }
            return;
        }

        _isSlideInFlight = true;
        MainViewContainer.CacheMode = SlideCache;
        EqualizerContainer.CacheMode = SlideCache;
        _eqNavProgress.SetTarget(open ? 1.0 : 0.0);
    }

    public void RenderDeviceState(AirPodsDeviceState state)
    {
        _isUpdatingUi = true;
        try
        {
            var loc = Loc.Current;
            loc.Language = _manager.Settings.Language;

            SettingsButton.ToolTip = loc.SettingsTitle;
            CloseButton.ToolTip = loc.IsEn ? "Close to Tray" : "Закрыть в трей";

            DeviceNameText.Text = state.FriendlyName;
            SettingsPanel.RefreshAboutSection(state);

            var caps = DeviceCapabilitiesService.GetCapabilities(state.ResolvedModel);

            // Hero artwork with smooth spring transition when model changes
            string? heroPath = _manager.AssetManager.GetHeroImagePath(state.ResolvedModel, state.DetectedColor);
            UpdateHeroImage(heroPath, state.ResolvedModel, state.IsConnected);

            // Status line
            if (!state.IsBluetoothEnabled)
            {
                StatusText.Text = loc.StatusBluetoothOff;
                StatusDot.Fill = (Brush)Application.Current.Resources["BatteryAmberBrush"];
            }
            else if (state.IsConnected)
            {
                StatusText.Text = loc.FormatEarSummary(state.EarStateLeft, state.EarStateRight, caps.IsOverEarSingleBattery);
                StatusDot.Fill = (Brush)Application.Current.Resources["BatteryGreenBrush"];
            }
            else
            {
                StatusText.Text = loc.StatusDisconnected;
                StatusDot.Fill = (Brush)Application.Current.Resources["TertiaryTextBrush"];
            }

            if (state.IsConnected && state.IsBluetoothEnabled)
            {
                ConnectedPanel.Visibility = Visibility.Visible;
                DisconnectedPanel.Visibility = Visibility.Collapsed;

                UpdateBatteryRings(state, caps, loc);

                // Listening modes (hidden entirely on non-ANC models like AirPods 1/2/3/4 standard!)
                var modes = caps.GetAvailableModes(_manager.Settings.AllowOffModeInBar && state.AllowOffListeningMode);
                if (modes.Count > 0)
                {
                    ModeBar.Visibility = Visibility.Visible;
                    ModeBar.Configure(modes, state.EffectiveListeningMode, state.IsAdvancedControlAvailable, showLabelsUpdateOnly: true);

                    string? pillText = GetServiceAttentionPill(state, loc);
                    DriverNoticePill.Visibility = pillText is not null ? Visibility.Visible : Visibility.Collapsed;
                    if (pillText is not null)
                        DriverNoticeText.Text = pillText;
                }
                else
                {
                    ModeBar.Visibility = Visibility.Collapsed;
                    DriverNoticePill.Visibility = Visibility.Collapsed;
                }

                // Additional grouped Apple controls
                bool hasConv = caps.SupportsConversationAwareness;
                bool hasPers = caps.SupportsPersonalizedVolume;

                RowConversation.Visibility = hasConv ? Visibility.Visible : Visibility.Collapsed;
                DivConversation.Visibility = hasConv ? Visibility.Visible : Visibility.Collapsed;
                ToggleConversation.IsChecked = state.ConversationAwarenessEnabled == true;
                ToggleConversation.IsEnabled = state.IsAdvancedControlAvailable;
                LblConversation.Text = loc.ConversationAwareness;
                LblConversation.Opacity = state.IsAdvancedControlAvailable ? 1.0 : 0.55;

                RowPersonalizedVol.Visibility = hasPers ? Visibility.Visible : Visibility.Collapsed;
                DivPersonalizedVol.Visibility = hasPers ? Visibility.Visible : Visibility.Collapsed;
                TogglePersonalizedVol.IsChecked = state.PersonalizedVolumeEnabled == true;
                TogglePersonalizedVol.IsEnabled = state.IsAdvancedControlAvailable;
                LblPersonalizedVol.Text = loc.PersonalizedVolume;
                LblPersonalizedVol.Opacity = state.IsAdvancedControlAvailable ? 1.0 : 0.55;

                LblEarDetection.Text = loc.AutoPauseTitle;
                ToggleEarDetection.IsChecked = _manager.Settings.AutoPauseOnEarRemove;

                // Hardware Custom Equalizer entry row (shown only on supported AirPods models)
                bool hasEq = caps.SupportsCustomEq;
                RowEqualizer.Visibility = hasEq ? Visibility.Visible : Visibility.Collapsed;
                DivEqualizer.Visibility = hasEq ? Visibility.Visible : Visibility.Collapsed;
                LblEqualizer.Text = loc.EqualizerTitle;
                ValEqualizerMode.Text = state.CustomEq.IsCustom ? loc.EqualizerCustom : loc.EqualizerRecommended;
                RowEqualizer.Opacity = state.IsAdvancedControlAvailable ? 1.0 : 0.65;
            }
            else
            {
                ConnectedPanel.Visibility = Visibility.Collapsed;
                DisconnectedPanel.Visibility = Visibility.Visible;
                BtnConnectPrimary.Content = loc.Connect;
                BtnOpenBtSettings.Content = loc.BluetoothSettings;
            }

            if (_isEqualizerOpen)
            {
                EqualizerPanel.RefreshUI(state, animate: true);
            }

            if (_manager.IsDemoMode && _manager.DemoProvider is not null)
            {
                DemoBtnToggleConn.Content = loc.DemoToggleConnect;
                DemoBtnToggleDriver.Content = _manager.DemoProvider.SimulateDriverConnected
                    ? loc.DemoBannerDriverOn
                    : loc.DemoBannerDriverOff;
                DemoBtnPopup.Content = loc.DemoPopupPreview;
            }
        }
        finally
        {
            _isUpdatingUi = false;
        }
    }

    private void UpdateHeroImage(string? path, AirPodsModel model, bool isConnected)
    {
        bool changed = !string.Equals(path, _loadedHeroPath, StringComparison.OrdinalIgnoreCase);
        bool modelChanged = model != _lastRenderedModel && _lastRenderedModel != AirPodsModel.Unknown;

        double targetOpacity = isConnected ? 1.0 : 0.52;

        if (changed && !string.IsNullOrEmpty(path) && File.Exists(path))
        {
            _loadedHeroPath = path;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.DecodePixelWidth = 512;
            bmp.EndInit();
            bmp.Freeze();

            if (modelChanged && !SpringScheduler.ShouldReduceMotion)
            {
                _heroScale.SnapTo(0.91);
                _heroOpacity.SnapTo(0.15);
                HeroImage.Source = bmp;
                _heroScale.SetTarget(1.0);
                _heroOpacity.SetTarget(targetOpacity);
            }
            else
            {
                HeroImage.Source = bmp;
                _heroOpacity.SetTarget(targetOpacity);
            }
        }
        else
        {
            _heroOpacity.SetTarget(targetOpacity);
        }

        _lastRenderedModel = model;
    }

    private void UpdateBatteryRings(AirPodsDeviceState state, DeviceCapabilities caps, Loc loc)
    {
        var bat = state.Battery;

        if (caps.IsOverEarSingleBattery)
        {
            ThreeRingPanel.Visibility = Visibility.Collapsed;
            RingSingle.Visibility = Visibility.Visible;
            string? maxThumb = _manager.AssetManager.GetHeroImagePath(state.ResolvedModel, state.DetectedColor);
            RingSingle.Update(bat.SinglePercent, bat.IsSingleCharging, loc.BatteryCharge, maxThumb);
        }
        else
        {
            ThreeRingPanel.Visibility = Visibility.Visible;
            RingSingle.Visibility = Visibility.Collapsed;

            string? leftImg = _manager.AssetManager.GetComponentImagePath(state.ResolvedModel, "left");
            string? rightImg = _manager.AssetManager.GetComponentImagePath(state.ResolvedModel, "right");
            string? caseImg = _manager.AssetManager.GetComponentImagePath(state.ResolvedModel, "case");

            RingLeft.Update(bat.LeftPercent, bat.IsLeftCharging, loc.BatteryLeft, leftImg);
            RingRight.Update(bat.RightPercent, bat.IsRightCharging, loc.BatteryRight, rightImg);

            string? staleTime = (!bat.CasePercent.HasValue && bat.LastKnownCasePercent.HasValue && bat.LastKnownCaseUpdatedAt.HasValue)
                ? bat.LastKnownCaseUpdatedAt.Value.LocalDateTime.ToString("HH:mm")
                : null;
            RingCase.Update(bat.EffectiveCasePercent, bat.IsCaseCharging, loc.BatteryCase, caseImg, staleTime);
        }
    }

    private void SetupSprings()
    {
        _heroScale.Updated = (v, _) => { HeroScale.ScaleX = v; HeroScale.ScaleY = v; };
        _heroOpacity.Updated = (v, _) => HeroImage.Opacity = Math.Clamp(v, 0, 1);

        _navProgress.Updated = (p, _) =>
        {
            double width = ActualWidth > 100 ? ActualWidth : Width;
            MainSlide.X = -p * (width * 0.25);
            MainViewContainer.Opacity = Math.Clamp(1.0 - p * 1.15, 0, 1);
            SettingsSlide.X = (1.0 - p) * width;
            SettingsContainer.Opacity = Math.Clamp(p * 1.15, 0, 1);
        };
        _navProgress.Settled = () =>
        {
            _isSlideInFlight = false;
            MainViewContainer.CacheMode = null;
            SettingsContainer.CacheMode = null;
            if (!_isSettingsOpen && _navProgress.Target == 0)
            {
                SettingsContainer.Visibility = Visibility.Collapsed;
                MainViewContainer.Visibility = Visibility.Visible;
            }
            else if (_isSettingsOpen && _navProgress.Target == 1)
            {
                MainViewContainer.Visibility = Visibility.Collapsed;
            }
        };

        _styleNavProgress.Updated = (p, _) =>
        {
            double width = ActualWidth > 100 ? ActualWidth : Width;
            SettingsSlide.X = -p * (width * 0.25);
            SettingsContainer.Opacity = Math.Clamp(1.0 - p * 1.15, 0, 1);
            StyleSlide.X = (1.0 - p) * width;
            StyleContainer.Opacity = Math.Clamp(p * 1.15, 0, 1);
        };
        _styleNavProgress.Settled = () =>
        {
            _isSlideInFlight = false;
            SettingsContainer.CacheMode = null;
            StyleContainer.CacheMode = null;
            if (!_isStyleOpen && _styleNavProgress.Target == 0)
            {
                StyleContainer.Visibility = Visibility.Collapsed;
                SettingsContainer.Visibility = Visibility.Visible;
            }
            else if (_isStyleOpen && _styleNavProgress.Target == 1)
            {
                SettingsContainer.Visibility = Visibility.Collapsed;
            }
        };

        _eqNavProgress.Updated = (p, _) =>
        {
            double width = ActualWidth > 100 ? ActualWidth : Width;
            MainSlide.X = -p * (width * 0.25);
            MainViewContainer.Opacity = Math.Clamp(1.0 - p * 1.15, 0, 1);
            EqualizerSlide.X = (1.0 - p) * width;
            EqualizerContainer.Opacity = Math.Clamp(p * 1.15, 0, 1);
        };
        _eqNavProgress.Settled = () =>
        {
            _isSlideInFlight = false;
            MainViewContainer.CacheMode = null;
            EqualizerContainer.CacheMode = null;
            if (!_isEqualizerOpen && _eqNavProgress.Target == 0)
            {
                EqualizerContainer.Visibility = Visibility.Collapsed;
                MainViewContainer.Visibility = Visibility.Visible;
                if (_eqOpenedFromSettings)
                {
                    _eqOpenedFromSettings = false;
                    NavigateToSettings(true);
                }
            }
            else if (_isEqualizerOpen && _eqNavProgress.Target == 1)
            {
                MainViewContainer.Visibility = Visibility.Collapsed;
            }
        };
    }

    private void SetupNoiseTexture()
    {
        string? noisePath = _manager.AssetManager.GetNoiseTexturePath();
        if (string.IsNullOrEmpty(noisePath) || !File.Exists(noisePath)) return;

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(noisePath, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();

        NoiseOverlay.Fill = new ImageBrush(bmp)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 256, 256),
            ViewportUnits = BrushMappingMode.Absolute
        };
    }

    private void SetupDemoModeIfEnabled()
    {
        if (!_manager.IsDemoMode || _manager.DemoProvider is null) return;

        DemoBadge.Visibility = Visibility.Visible;
        DemoToolbar.Visibility = Visibility.Visible;
        Height = 790;

        foreach (var preset in _manager.DemoProvider.Presets)
            DemoModelCombo.Items.Add(preset.Label);
        DemoModelCombo.SelectedIndex = 0;
    }

    private static string? GetServiceAttentionPill(AirPodsDeviceState state, Loc loc)
    {
        if (state.IsAdvancedControlAvailable)
            return null;

        return state.ServiceStatus switch
        {
            AerisServiceStatus.RestartRequired => loc.PillServiceRestartRequired,
            AerisServiceStatus.NativeGuard => loc.PillServiceGuardTripped,
            AerisServiceStatus.Starting => loc.PillServiceStarting,
            AerisServiceStatus.Running => loc.PillServiceStarting,
            AerisServiceStatus.Unsupported => loc.PillServiceUnsupported,
            _ => loc.PillServiceUnavailable
        };
    }

    private async void OnModeClicked(object? sender, ListeningMode mode)
    {
        if (!_manager.CurrentState.IsAdvancedControlAvailable)
        {
            if (_manager.CurrentState.IsConnected)
            {
                bool reconnected = await _manager.ReconnectAapChannelAsync();
                if (reconnected)
                {
                    await _manager.SetListeningModeAsync(mode);
                    return;
                }
            }
            ShowInlineFeedback(GetServiceAttentionPill(_manager.CurrentState, Loc.Current) ?? Loc.Current.ControlChannelStartingHint);
            return;
        }
        await _manager.SetListeningModeAsync(mode);
    }

    private void ShowInlineFeedback(string message)
    {
        _toastCts?.Cancel();
        _toastCts = new CancellationTokenSource();
        var ct = _toastCts.Token;

        InlineFeedbackText.Text = message;
        InlineFeedbackText.Visibility = Visibility.Visible;
        InlineFeedbackText.Opacity = 1.0;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2800, ct);
                Dispatcher.Invoke(() =>
                {
                    InlineFeedbackText.Opacity = 0.0;
                    InlineFeedbackText.Visibility = Visibility.Collapsed;
                });
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => NavigateToSettings(true);
    private void OnEqualizerRowClick(object sender, MouseButtonEventArgs e) => NavigateToEqualizer(true, fromSettings: false);
    private void OnCloseClick(object sender, RoutedEventArgs e) => HideToTrayAnimated();
    private async void OnDriverNoticeClick(object sender, MouseButtonEventArgs e)
    {
        if (_manager.CurrentState.ServiceStatus == AerisServiceStatus.NativeGuard)
        {
            _manager.RetryServiceTakeover();
            ShowInlineFeedback(Loc.Current.DevRetrySent);
            return;
        }
        if (_manager.CurrentState.ServiceStatus is AerisServiceStatus.Running or AerisServiceStatus.Starting &&
            _manager.CurrentState.IsConnected)
        {
            bool connected = await _manager.ReconnectAapChannelAsync();
            if (connected) return;
        }
        NavigateToSettings(true);
    }

    private async void OnConnectClick(object sender, RoutedEventArgs e)
    {
        if (!BtnConnectPrimary.IsEnabled) return;
        BtnConnectPrimary.IsEnabled = false;
        BtnConnectPrimary.Content = Loc.Current.ConnectingToPc;
        try
        {
            await _manager.ConnectOrOpenSettingsAsync();
        }
        finally
        {
            BtnConnectPrimary.IsEnabled = true;
            BtnConnectPrimary.Content = Loc.Current.Connect;
        }
    }

    private void OnOpenBtSettingsClick(object sender, RoutedEventArgs e) =>
        BluetoothDeviceService.OpenWindowsBluetoothSettings();

    private async void OnConversationToggled(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        await _manager.SetConversationAwarenessAsync(ToggleConversation.IsChecked == true);
    }

    private async void OnPersonalizedVolToggled(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        await _manager.SetPersonalizedVolumeAsync(TogglePersonalizedVol.IsChecked == true);
    }

    private void OnEarDetectionToggled(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        _manager.Settings.AutoPauseOnEarRemove = ToggleEarDetection.IsChecked == true;
        _manager.SaveSettings();
    }

    private void OnDemoModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_manager.IsDemoMode || DemoModelCombo.SelectedIndex < 0) return;
        _manager.SelectDemoPreset(DemoModelCombo.SelectedIndex);
    }

    private async void OnDemoToggleConn(object sender, RoutedEventArgs e) =>
        await _manager.ConnectOrOpenSettingsAsync();

    private void OnDemoToggleDriver(object sender, RoutedEventArgs e) =>
        _manager.ToggleDemoDriver();

    private void OnDemoPopupClick(object sender, RoutedEventArgs e) =>
        _showPopupAction();

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_allowRealClose)
        {
            e.Cancel = true;
            HideToTrayAnimated();
        }
    }
}

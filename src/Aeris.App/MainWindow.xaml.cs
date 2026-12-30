using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aeris.App.Controls;
using Aeris.App.DesignSystem;
using Aeris.App.Interop;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.App.Rendering;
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
    private readonly Func<bool>? _reloadHotkeysAction;

    // GPU-composited real-time springs (zero layout thrashing at 60-240Hz)
    private readonly SpringValue _heroScale = new(1.0, 0.88, 0.28);
    private readonly SpringValue _heroOpacity = new(1.0, 1.0, 0.20);
    private readonly SpringValue _navProgress = new(0.0, 0.96, 0.28); // 0 = Main, 1 = Settings
    private readonly SpringValue _styleNavProgress = new(0.0, 0.96, 0.28); // 0 = Settings, 1 = Style
    private readonly SpringValue _eqNavProgress = new(0.0, 0.96, 0.28); // 0 = Main, 1 = Equalizer
    private readonly SpringValue _windowOpenScale = new(1.0, 0.88, 0.24);
    private readonly SpringValue _windowOpenOpacity = new(1.0, 1.0, 0.16);
    private readonly SpringValue _windowOpenY = new(0.0, 0.88, 0.24);

    private bool _isSettingsOpen;
    private bool _isStyleOpen;
    private bool _isEqualizerOpen;
    private bool _eqOpenedFromSettings;
    private bool _isSlideInFlight;
    private bool _isHidingToTray;
    private bool _isTrafficHover;
    private bool _allowRealClose;
    private bool _isUpdatingUi;

    public event EventHandler<(bool OpenSettings, bool OpenStyle, double Left, double Top)>? RecreateWindowRequested;
    private string? _loadedHeroPath;
    private AirPodsModel _lastRenderedModel = AirPodsModel.Unknown;
    private CancellationTokenSource? _toastCts;

    // Smooth GPU-composited ambient aura animation (Fallback mode timer; Hardware GPU mode uses native VSync)
    private readonly Stopwatch _auraClock = Stopwatch.StartNew();
    private readonly DispatcherTimer _auraTimer;

    // Unified Direct3D 11 Liquid Glass + ListeningModeVisualizer state (zero per-frame allocations)
    private readonly ListeningModeVisualizer _modeVisualizer = new();
    private readonly LiquidGlassToggleAdapter _toggleConvAdapter;
    private readonly LiquidGlassToggleAdapter _togglePersAdapter;
    private readonly LiquidGlassToggleAdapter _toggleEarAdapter;
    private readonly GlassElementDescriptor[] _gpuElements = new GlassElementDescriptor[16];
    private readonly SpringValue _settingsBtnPress = new(0.0, 0.86, 0.16);
    private readonly SpringValue _closeBtnPress = new(0.0, 0.86, 0.16);
    private bool _gpuLoopHooked;
    private bool _gpuFrameDirty = true;
    private TimeSpan _lastGpuRenderTime = TimeSpan.MinValue;
    private bool _hardwareGlassBindingsApplied;

    public MainWindow(
        AirPodsManager manager,
        Func<TrayAnchorRect?> anchorProvider,
        Action showPopupAction,
        Action? showWelcomeAction = null,
        Func<bool>? reloadHotkeysAction = null)
    {
        InitializeComponent();
        _manager = manager;
        _anchorProvider = anchorProvider;
        _showPopupAction = showPopupAction;
        _showWelcomeAction = showWelcomeAction;
        _reloadHotkeysAction = reloadHotkeysAction;

        // Enable true per-pixel alpha BEFORE HWND creation in macOS mode so Windows 11 DWM never
        // paints an 8px corner frame/scrap outside our anti-aliased 22px macOS Tahoe rounded corners.
        if (_manager.Settings.MacOsWindowStyle)
        {
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, null);
            AllowsTransparency = true;
        }

        ModeBar.SetAssetManager(_manager.AssetManager);
        RingSingle.SetRingSize(72, 42, 5.4);

        SetupNoiseTexture();
        SetupSprings();
        SetupDemoModeIfEnabled();

        SpringInteraction.AttachPressScale(SettingsButton, 0.90);
        SpringInteraction.AttachPressScale(CloseButton, 0.90);
        SpringInteraction.AttachPressScale(BtnConnectPrimary, 0.97);
        SpringInteraction.AttachPressScale(BtnOpenBtSettings, 0.97);

        _toggleConvAdapter = new LiquidGlassToggleAdapter(ToggleConversation);
        _togglePersAdapter = new LiquidGlassToggleAdapter(TogglePersonalizedVol);
        _toggleEarAdapter = new LiquidGlassToggleAdapter(ToggleEarDetection);

        WireLiquidGlassEvents();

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
        SettingsPanel.AppearanceChanged += (_, _) =>
        {
            ApplyCurrentThemeAndBackdrop(forceBackdropReapply: true);
            StylePanel.RefreshUI();
        };
        SettingsPanel.EqualizerRequested += (_, _) => NavigateToEqualizer(true, fromSettings: true);
        SettingsPanel.ReplayWelcomeRequested += (_, _) =>
        {
            NavigateToSettings(false);
            _showWelcomeAction?.Invoke();
        };
        SettingsPanel.HotkeysChanged += () => _reloadHotkeysAction?.Invoke() ?? true;

        StylePanel.Bind(_manager);
        StylePanel.BackRequested += (_, _) => NavigateToStyle(false);
        StylePanel.AppearanceChanged += (_, _) =>
        {
            ApplyCurrentThemeAndBackdrop();
            SettingsPanel.RefreshUI();
        };
        StylePanel.OpacityChanged += (_, _) =>
        {
            bool isDark = ThemeService.ResolveIsDark(_manager.Settings.Theme);
            bool useAcrylic = _manager.Settings.EnableTransparency && SystemAppearanceReader.IsSystemTransparencyEnabled();
            bool isClear = ThemeService.ResolveGlassLookIsClear(_manager.Settings.GlassLook);
            WindowBackdropHelper.ApplyWindows11Acrylic(
                this, isDark, useAcrylic, isClear, _manager.Settings.GlassOpacity,
                isMacOsStyle: _manager.Settings.MacOsWindowStyle,
                enableBlur: _manager.Settings.EnableBackgroundBlur);
            RequestGpuFrame();
        };

        EqualizerPanel.Bind(_manager);
        EqualizerPanel.BackRequested += (_, _) => NavigateToEqualizer(false);
        EqualizerPanel.VisualStateChanged += (_, _) => RequestGpuFrame();

        _manager.StateChanged += (_, state) => Dispatcher.BeginInvoke(() => RenderDeviceState(state));
        _manager.VolumeChanged += (_, vol) => Dispatcher.BeginInvoke(() => VolumeSlider.SetState(vol.Level, vol.IsMuted, vol.IsAvailable));
        _manager.StatusMessageRequested += (_, msg) => Dispatcher.BeginInvoke(() => ShowInlineFeedback(msg));

        SourceInitialized += (_, _) =>
        {
            ApplyCurrentThemeAndBackdrop(forceBackdropReapply: true);
        };
        Loaded += (_, _) =>
        {
            GlassViewport.EnsureInitialized();
            ApplyCurrentThemeAndBackdrop(forceBackdropReapply: true);
            RenderDeviceState(_manager.CurrentState);
            var v = _manager.CurrentVolume;
            VolumeSlider.SetState(v.Level, v.IsMuted, v.IsAvailable);
            _toggleConvAdapter.SnapToCurrentState();
            _togglePersAdapter.SnapToCurrentState();
            _toggleEarAdapter.SnapToCurrentState();
            GlassViewport.ForceRebindBackBuffer();
            RequestGpuFrame();
        };
        SizeChanged += (_, _) =>
        {
            UpdateWindowClipGeometry();
            bool needsRgn = _manager.Settings.MacOsWindowStyle && _manager.Settings.EnableTransparency && _manager.Settings.EnableBackgroundBlur && SystemAppearanceReader.IsSystemTransparencyEnabled();
            WindowBackdropHelper.ApplyMacOsCornerRegion(this, _manager.Settings.MacOsWindowStyle, needsRgn, 22.0);
            RequestGpuFrame();
        };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                StopGpuRenderLoop();
                SetAuraAnimationRunning(false);
            }
            else if (IsVisible)
            {
                GlassViewport.ForceRebindBackBuffer();
                ApplyCurrentThemeAndBackdrop(forceBackdropReapply: true);
                RequestGpuFrame();
            }
        };
        Activated += (_, _) =>
        {
            UpdateTrafficLightsVisualState();
            GlassViewport.ForceRebindBackBuffer();
            RequestGpuFrame();
        };
        Deactivated += (_, _) => UpdateTrafficLightsVisualState();
        _auraTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Background, OnAuraTick, Dispatcher);
        _auraTimer.Stop();

        Closing += OnWindowClosing;
        Closed += (_, _) =>
        {
            StopGpuRenderLoop();
            SetAuraAnimationRunning(false);
            GlassViewport.Dispose();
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

    public void ApplyCurrentThemeAndBackdrop(bool forceBackdropReapply = false)
    {
        bool isDark = ThemeService.ResolveIsDark(_manager.Settings.Theme);
        bool isClear = ThemeService.ResolveGlassLookIsClear(_manager.Settings.GlassLook);
        bool useAcrylic = _manager.Settings.EnableTransparency && SystemAppearanceReader.IsSystemTransparencyEnabled();
        SpringScheduler.ReduceMotionOverride = _manager.Settings.ReduceMotion;
        SmoothSpringScrollBehavior.GlobalEnabled = _manager.Settings.SmoothScrolling;

        string accentHex = _manager.Settings.FollowWindowsAccent
            ? (SystemAppearanceReader.GetWindowsAccentColorHex() ?? _manager.Settings.AccentColorHex)
            : _manager.Settings.AccentColorHex;

        ThemeService.Apply(
            _manager.Settings.Theme,
            _manager.Settings.EnableTransparency,
            _manager.Settings.GlassOpacity,
            _manager.Settings.BackgroundTintHex,
            accentHex,
            _manager.Settings.BackgroundStyle,
            _manager.Settings.GlassLook);
        WindowBackdropHelper.ApplyWindows11Acrylic(
            this, isDark, useAcrylic, isClear, _manager.Settings.GlassOpacity,
            forceReapply: forceBackdropReapply,
            isMacOsStyle: _manager.Settings.MacOsWindowStyle,
            enableBlur: _manager.Settings.EnableBackgroundBlur);
        ApplyMacOsWindowStyle(isDark);
        UpdateHardwareGlassBindings();
        UpdateAmbientAura(isDark, useAcrylic);
        ModeBar.RefreshTheme();
        VolumeSlider.RefreshTheme();
        EqualizerPanel.RefreshTheme();
        RenderDeviceState(_manager.CurrentState);
        RequestGpuFrame();
    }

    private void UpdateAmbientAura(bool isDark, bool useAcrylic)
    {
        if (GlassViewport.IsHardwareActive)
        {
            AmbientAuraCanvas.Visibility = Visibility.Collapsed;
            NoiseOverlay.Visibility = Visibility.Collapsed;
            SetAuraAnimationRunning(false);
            RequestGpuFrame();
            return;
        }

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
        bool wasVisible = IsVisible && !_isHidingToTray;
        _isHidingToTray = false;
        new WindowInteropHelper(this).EnsureHandle();
        WindowBackdropHelper.PositionAnchoredToTray(this, _anchorProvider(), 12);

        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        ApplyCurrentThemeAndBackdrop(forceBackdropReapply: !wasVisible);
        WindowBackdropHelper.PositionAnchoredToTray(this, _anchorProvider(), 12);
        WindowBackdropHelper.DismissTrayOverflowAndActivate(this);
        Activate();
        GlassViewport.ForceRebindBackBuffer();

        if (!wasVisible && !SpringScheduler.ShouldReduceMotion)
        {
            _windowOpenScale.Configure(0.84, 0.24);
            _windowOpenOpacity.Configure(1.0, 0.16);
            _windowOpenY.Configure(0.84, 0.24);
            _windowOpenScale.SnapTo(0.94);
            _windowOpenOpacity.SnapTo(0.0);
            _windowOpenY.SnapTo(10.0);
            _windowOpenScale.SetTarget(1.0);
            _windowOpenOpacity.SetTarget(1.0);
            _windowOpenY.SetTarget(0.0);
        }
        else
        {
            _windowOpenScale.SnapTo(1.0);
            _windowOpenOpacity.SnapTo(1.0);
            _windowOpenY.SnapTo(0.0);
        }

        RequestGpuFrame();
    }

    public void HideToTrayAnimated()
    {
        if (!IsVisible || _isHidingToTray) return;

        if (SpringScheduler.ShouldReduceMotion)
        {
            StopGpuRenderLoop();
            SetAuraAnimationRunning(false);
            Hide();
            return;
        }

        _isHidingToTray = true;
        _windowOpenScale.Configure(0.96, 0.16);
        _windowOpenOpacity.Configure(1.0, 0.12);
        _windowOpenY.Configure(0.96, 0.16);
        _windowOpenScale.SetTarget(0.95);
        _windowOpenOpacity.SetTarget(0.0);
        _windowOpenY.SetTarget(8.0);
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

        _isSlideInFlight = true;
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

            // Sync cinematic ListeningModeVisualizer strictly with real AirPods hardware confirmations
            _modeVisualizer.SyncDeviceState(state, SpringScheduler.ShouldReduceMotion, out bool wasRejectedRollback);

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
                bool allowOff = _manager.Settings.AllowOffModeInBar && (state.EffectiveAllowOff ?? true);
                var modes = caps.GetAvailableModes(allowOff);
                if (modes.Count > 0)
                {
                    ModeBar.Visibility = Visibility.Visible;
                    if (wasRejectedRollback)
                        ModeBar.RollbackToMode(state.ConfirmedListeningMode);
                    else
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
                ToggleConversation.IsChecked = state.EffectiveConversationAwareness == true;
                ToggleConversation.IsEnabled = state.IsAdvancedControlAvailable;
                LblConversation.Text = loc.ConversationAwareness;
                LblConversation.Opacity = state.IsAdvancedControlAvailable ? 1.0 : 0.55;

                RowPersonalizedVol.Visibility = hasPers ? Visibility.Visible : Visibility.Collapsed;
                DivPersonalizedVol.Visibility = hasPers ? Visibility.Visible : Visibility.Collapsed;
                TogglePersonalizedVol.IsChecked = state.EffectivePersonalizedVolume == true;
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
            RequestGpuFrame();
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

        _windowOpenScale.Updated = (s, _) => { WindowAnimScale.ScaleX = s; WindowAnimScale.ScaleY = s; };
        _windowOpenY.Updated = (y, _) => WindowAnimTranslate.Y = y;
        _windowOpenOpacity.Updated = (o, _) => WindowSurface.Opacity = Math.Clamp(o, 0, 1);
        _windowOpenOpacity.Settled = () =>
        {
            if (_isHidingToTray && _windowOpenOpacity.Target <= 0.01)
            {
                _isHidingToTray = false;
                StopGpuRenderLoop();
                SetAuraAnimationRunning(false);
                Hide();
                WindowSurface.Opacity = 1.0;
                WindowAnimScale.ScaleX = 1.0;
                WindowAnimScale.ScaleY = 1.0;
                WindowAnimTranslate.Y = 0.0;
            }
        };

        _navProgress.Updated = (p, _) =>
        {
            double width = ActualWidth > 100 ? ActualWidth : Width;
            MainSlide.X = -p * (width * 0.25);
            MainViewContainer.Opacity = Math.Clamp(1.0 - p * 1.15, 0, 1);
            SettingsSlide.X = (1.0 - p) * width;
            SettingsContainer.Opacity = Math.Clamp(p * 1.15, 0, 1);
            RequestGpuFrame();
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
            RequestGpuFrame();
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
            RequestGpuFrame();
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
            RequestGpuFrame();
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

    private void OnMacMinimizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMacPinToggleClick(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        bool en = Loc.Current.IsEn;
        ShowInlineFeedback(Topmost
            ? (en ? "Pinned on top" : "Закреплено поверх окон")
            : (en ? "Unpinned" : "Откреплено"));
        UpdateTrafficLightsVisualState();
    }

    private void OnTrafficLightsMouseEnter(object sender, MouseEventArgs e)
    {
        _isTrafficHover = true;
        UpdateTrafficLightsVisualState();
    }

    private void OnTrafficLightsMouseLeave(object sender, MouseEventArgs e)
    {
        _isTrafficHover = false;
        UpdateTrafficLightsVisualState();
    }

    private void ApplyMacOsWindowStyle(bool isDark)
    {
        bool mac = _manager.Settings.MacOsWindowStyle;

        // If user toggled macOS mode live while window is open, seamlessly recreate the window
        // so AllowsTransparency matches (true for macOS 22px per-pixel alpha, false for Win11 8px Acrylic).
        if (IsLoaded && mac != AllowsTransparency && RecreateWindowRequested is not null)
        {
            RecreateWindowRequested.Invoke(this, (_isSettingsOpen, _isStyleOpen, Left, Top));
            return;
        }

        double corner = mac ? 22.0 : 8.0;
        WindowSurface.CornerRadius = new CornerRadius(corner);

        MacOsWindowRim.Visibility = mac ? Visibility.Visible : Visibility.Collapsed;
        TrafficLightsPanel.Visibility = mac ? Visibility.Visible : Visibility.Collapsed;
        CloseButton.Visibility = mac ? Visibility.Collapsed : Visibility.Visible;

        if (mac)
        {
            SettingsButton.HorizontalAlignment = HorizontalAlignment.Right;
            SettingsButton.Margin = new Thickness(0, 8, 18, 0);
        }
        else
        {
            SettingsButton.HorizontalAlignment = HorizontalAlignment.Left;
            SettingsButton.Margin = new Thickness(18, 8, 0, 0);
        }

        UpdateWindowClipGeometry();
        bool needsRgn = mac && _manager.Settings.EnableTransparency && _manager.Settings.EnableBackgroundBlur && SystemAppearanceReader.IsSystemTransparencyEnabled();
        WindowBackdropHelper.ApplyMacOsCornerRegion(this, mac, needsRgn, corner);
        UpdateTrafficLightsVisualState();
    }

    private void UpdateWindowClipGeometry()
    {
        double w = WindowRootGrid.ActualWidth > 20 ? WindowRootGrid.ActualWidth : Width;
        double h = WindowRootGrid.ActualHeight > 20 ? WindowRootGrid.ActualHeight : Height;
        if (w < 20 || h < 20) return;

        double corner = _manager.Settings.MacOsWindowStyle ? 22.0 : 8.0;
        var clip = new RectangleGeometry(new Rect(0, 0, w, h), corner, corner);
        clip.Freeze();
        WindowRootGrid.Clip = clip;
    }

    private void UpdateTrafficLightsVisualState()
    {
        if (TrafficLightsPanel.Visibility != Visibility.Visible) return;

        // Always keep traffic lights vivid (even on Alt-Tab / inactive window); hover reveals all 3 glyphs simultaneously
        TrafficLightsPanel.Tag = _isTrafficHover ? 1.0 : 0.0;

        BtnMacClose.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x5F, 0x57));
        BtnMacClose.BorderBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0x44, 0x3E));
        BtnMacMinimize.Background = new SolidColorBrush(Color.FromRgb(0xFE, 0xBC, 0x2E));
        BtnMacMinimize.BorderBrush = new SolidColorBrush(Color.FromRgb(0xD8, 0x9E, 0x24));
        BtnMacZoom.Background = new SolidColorBrush(Topmost ? Color.FromRgb(0x34, 0xD8, 0x52) : Color.FromRgb(0x28, 0xC8, 0x40));
        BtnMacZoom.BorderBrush = new SolidColorBrush(Color.FromRgb(0x1A, 0xAB, 0x29));
    }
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

    // =========================================================================
    // UNIFIED DIRECT3D 11 LIQUID GLASS & LISTENING MODE VISUALIZER PIPELINE
    // =========================================================================

    private void WireLiquidGlassEvents()
    {
        ModeBar.VisualStateChanged += (_, _) => RequestGpuFrame();
        VolumeSlider.VisualStateChanged += (_, _) => RequestGpuFrame();
        _modeVisualizer.VisualStateChanged += (_, _) => RequestGpuFrame();
        GlassViewport.FrontBufferRestored += (_, _) => RequestGpuFrame();
        Activated += (_, _) => RequestGpuFrame();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) RequestGpuFrame();
        };
        _toggleConvAdapter.VisualStateChanged += (_, _) => RequestGpuFrame();
        _togglePersAdapter.VisualStateChanged += (_, _) => RequestGpuFrame();
        _toggleEarAdapter.VisualStateChanged += (_, _) => RequestGpuFrame();

        _settingsBtnPress.Updated = (_, _) => RequestGpuFrame();
        _closeBtnPress.Updated = (_, _) => RequestGpuFrame();

        SettingsButton.PreviewMouseLeftButtonDown += (_, _) => _settingsBtnPress.SetTarget(1.0);
        SettingsButton.PreviewMouseLeftButtonUp += (_, _) => _settingsBtnPress.SetTarget(0.0);
        SettingsButton.MouseLeave += (_, _) => _settingsBtnPress.SetTarget(0.0);

        CloseButton.PreviewMouseLeftButtonDown += (_, _) => _closeBtnPress.SetTarget(1.0);
        CloseButton.PreviewMouseLeftButtonUp += (_, _) => _closeBtnPress.SetTarget(0.0);
        CloseButton.MouseLeave += (_, _) => _closeBtnPress.SetTarget(0.0);
    }

    private void UpdateHardwareGlassBindings()
    {
        bool active = GlassViewport.IsHardwareActive;
        if (_hardwareGlassBindingsApplied && active == (WindowSurface.Background == Brushes.Transparent))
            return;
        _hardwareGlassBindingsApplied = true;

        ModeBar.SetHardwareGlassActive(active);
        VolumeSlider.SetHardwareGlassActive(active);
        _toggleConvAdapter.SetHardwareGlassActive(active);
        _togglePersAdapter.SetHardwareGlassActive(active);
        _toggleEarAdapter.SetHardwareGlassActive(active);

        if (active)
        {
            WindowSurface.Background = Brushes.Transparent;
            AmbientAuraCanvas.Visibility = Visibility.Collapsed;
            TopSheenRect.Visibility = Visibility.Collapsed;
            NoiseOverlay.Visibility = Visibility.Collapsed;

            AdditionalControlsCard.Background = Brushes.Transparent;
            AdditionalControlsCard.BorderBrush = Brushes.Transparent;
            SettingsButton.Background = Brushes.Transparent;
            SettingsButton.BorderBrush = Brushes.Transparent;
            CloseButton.Background = Brushes.Transparent;
            CloseButton.BorderBrush = Brushes.Transparent;
        }
        else
        {
            WindowSurface.SetResourceReference(Border.BackgroundProperty, "WindowTintBrush");
            TopSheenRect.Visibility = Visibility.Visible;

            AdditionalControlsCard.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            AdditionalControlsCard.SetResourceReference(Border.BorderBrushProperty, "GlassRimBrush");
            SettingsButton.SetResourceReference(Control.BackgroundProperty, "SurfaceMutedBrush");
            SettingsButton.SetResourceReference(Control.BorderBrushProperty, "GlassRimBrush");
            CloseButton.SetResourceReference(Control.BackgroundProperty, "SurfaceMutedBrush");
            CloseButton.SetResourceReference(Control.BorderBrushProperty, "GlassRimBrush");
        }
    }

    private void OnWindowMouseMove(object sender, MouseEventArgs e)
    {
        if (!GlassViewport.IsHardwareActive) return;
        GlassViewport.Lighting.OnPointerMove(e.GetPosition(WindowRootGrid));
        RequestGpuFrame();
    }

    private void OnWindowMouseLeave(object sender, MouseEventArgs e)
    {
        if (!GlassViewport.IsHardwareActive) return;
        GlassViewport.Lighting.OnPointerLeave();
        RequestGpuFrame();
    }

    private void RequestGpuFrame()
    {
        _gpuFrameDirty = true;
        if (!IsVisible || !GlassViewport.IsHardwareActive)
            return;

        if (!_gpuLoopHooked)
        {
            _gpuLoopHooked = true;
            _lastGpuRenderTime = TimeSpan.MinValue;
            CompositionTarget.Rendering += OnGpuRendering;
        }
    }

    private void StopGpuRenderLoop()
    {
        if (_gpuLoopHooked)
        {
            _gpuLoopHooked = false;
            _lastGpuRenderTime = TimeSpan.MinValue;
            CompositionTarget.Rendering -= OnGpuRendering;
        }
    }

    private void OnGpuRendering(object? sender, EventArgs e)
    {
        if (!IsVisible || !GlassViewport.IsHardwareActive)
        {
            StopGpuRenderLoop();
            return;
        }

        double dt = 0.016;
        if (e is RenderingEventArgs rea)
        {
            if (rea.RenderingTime == _lastGpuRenderTime) return;
            if (_lastGpuRenderTime != TimeSpan.MinValue)
                dt = Math.Clamp((rea.RenderingTime - _lastGpuRenderTime).TotalSeconds, 0.001, 0.05);
            _lastGpuRenderTime = rea.RenderingTime;
        }

        _gpuFrameDirty = false;
        bool rendered = RenderGpuGlassFrame(dt);

        bool isDark = ThemeService.ResolveIsDark(_manager.Settings.Theme);
        var palette = ThemeService.GetAuraPalette(_manager.Settings.BackgroundStyle, _manager.Settings.AccentColorHex, isDark);
        bool auraActive = palette.ShowOrbs && _manager.Settings.AnimatedBackground && !SpringScheduler.ShouldReduceMotion;

        bool keepRunning =
            !rendered ||
            _gpuFrameDirty ||
            auraActive ||
            _modeVisualizer.IsAnimating ||
            ModeBar.IsAnimating ||
            VolumeSlider.IsAnimating ||
            EqualizerPanel.IsAnimating ||
            GlassViewport.Lighting.IsAnimating ||
            _toggleConvAdapter.IsAnimating ||
            _togglePersAdapter.IsAnimating ||
            _toggleEarAdapter.IsAnimating ||
            !_settingsBtnPress.IsSettled ||
            !_closeBtnPress.IsSettled ||
            _isSlideInFlight;

        if (!keepRunning)
        {
            StopGpuRenderLoop();
        }
    }

    private bool RenderGpuGlassFrame(double dt, bool offscreenForDocs = false)
    {
        double wDip = WindowRootGrid.ActualWidth;
        double hDip = WindowRootGrid.ActualHeight;
        if (wDip < 40 || hDip < 40) return false;

        bool isDark = ThemeService.ResolveIsDark(_manager.Settings.Theme);
        bool isClear = ThemeService.ResolveGlassLookIsClear(_manager.Settings.GlassLook);
        bool useAcrylic = _manager.Settings.EnableTransparency && SystemAppearanceReader.IsSystemTransparencyEnabled();
        bool effectiveDark = isDark;
        double glassTransparency = Math.Clamp(_manager.Settings.GlassOpacity, 0.0, 1.0);
        double density = 1.0 - glassTransparency;

        var palette = ThemeService.GetAuraPalette(_manager.Settings.BackgroundStyle, _manager.Settings.AccentColorHex, effectiveDark);
        Color accent = ThemeService.ResolveEffectiveAccentColor(_manager.Settings.AccentColorHex, effectiveDark);

        GlassViewport.Lighting.Step(dt);
        _modeVisualizer.Step(dt);

        // Compute base gradient matching Clear vs Tinted Liquid Glass exactly!
        // In Clear mode, alpha stays ultra-low (0.02..0.24) so the desktop content beneath shines cleanly through!
        // In Tinted mode, alpha is higher (0.28..0.88) for increased opacity and contrast.
        Vector4 baseTop, baseMid, baseBot;
        bool isLayeredMacOs = AllowsTransparency;
        bool isBlurEnabled = _manager.Settings.EnableBackgroundBlur;
        if (effectiveDark)
        {
            float aTop, aMid, aBot;
            if (!useAcrylic)
            {
                aTop = aMid = aBot = 1.0f;
            }
            else if (isLayeredMacOs)
            {
                // Layered macOS 22px glass: Blur ON = rich frosted studio glass; Blur OFF = lighter crystal-clear tint
                if (isBlurEnabled)
                {
                    aTop = (float)(isClear ? Math.Clamp(0.62 + density * 0.24, 0.62, 0.86) : Math.Clamp(0.80 + density * 0.14, 0.80, 0.94));
                    aMid = Math.Min(0.96f, aTop + 0.04f);
                    aBot = Math.Min(0.98f, aTop + 0.08f);
                }
                else
                {
                    aTop = (float)(isClear ? Math.Clamp(0.32 + density * 0.24, 0.32, 0.56) : Math.Clamp(0.58 + density * 0.20, 0.58, 0.78));
                    aMid = Math.Min(0.84f, aTop + 0.04f);
                    aBot = Math.Min(0.88f, aTop + 0.07f);
                }
            }
            else if (!isBlurEnabled)
            {
                // Windows 11 8px glass with OS Acrylic blur disabled
                aTop = (float)(isClear ? Math.Clamp(0.46 + density * 0.24, 0.46, 0.72) : Math.Clamp(0.72 + density * 0.18, 0.72, 0.90));
                aMid = Math.Min(0.94f, aTop + 0.04f);
                aBot = Math.Min(0.96f, aTop + 0.08f);
            }
            else
            {
                aTop = (float)(isClear ? Math.Clamp((6 + density * 48) / 255.0, 0.02, 0.24) : Math.Clamp((70 + density * 145) / 255.0, 0.27, 0.86));
                aMid = (float)(isClear ? Math.Clamp((10 + density * 52) / 255.0, 0.04, 0.27) : Math.Clamp((82 + density * 146) / 255.0, 0.32, 0.89));
                aBot = (float)(isClear ? Math.Clamp((14 + density * 56) / 255.0, 0.05, 0.29) : Math.Clamp((94 + density * 146) / 255.0, 0.37, 0.92));
            }
            baseTop = new Vector4(palette.BaseTop.R / 255f, palette.BaseTop.G / 255f, palette.BaseTop.B / 255f, aTop);
            baseMid = new Vector4(palette.BaseMid.R / 255f, palette.BaseMid.G / 255f, palette.BaseMid.B / 255f, aMid);
            baseBot = new Vector4(palette.BaseBot.R / 255f, palette.BaseBot.G / 255f, palette.BaseBot.B / 255f, aBot);
        }
        else
        {
            float aTop, aBot;
            if (!useAcrylic)
            {
                aTop = aBot = 1.0f;
            }
            else if (isLayeredMacOs)
            {
                aTop = isBlurEnabled
                    ? (float)(isClear ? Math.Clamp(0.68 + density * 0.20, 0.68, 0.88) : Math.Clamp(0.84 + density * 0.12, 0.84, 0.96))
                    : (float)(isClear ? Math.Clamp(0.38 + density * 0.24, 0.38, 0.62) : Math.Clamp(0.64 + density * 0.18, 0.64, 0.82));
                aBot = Math.Min(0.98f, aTop + 0.06f);
            }
            else if (!isBlurEnabled)
            {
                aTop = (float)(isClear ? Math.Clamp(0.56 + density * 0.22, 0.56, 0.78) : Math.Clamp(0.76 + density * 0.16, 0.76, 0.92));
                aBot = Math.Min(0.96f, aTop + 0.06f);
            }
            else
            {
                aTop = (float)(isClear ? Math.Clamp((12 + density * 58) / 255.0, 0.04, 0.29) : Math.Clamp((115 + density * 116) / 255.0, 0.45, 0.91));
                aBot = (float)(isClear ? Math.Clamp((18 + density * 64) / 255.0, 0.07, 0.33) : Math.Clamp((132 + density * 110) / 255.0, 0.52, 0.94));
            }
            Color lTop = palette.ShowOrbs ? BlendLightPreview(palette.Orb1, 0.92f) : Color.FromRgb(0xF6, 0xF7, 0xFA);
            Color lBot = palette.ShowOrbs ? BlendLightPreview(palette.Orb2, 0.90f) : Color.FromRgb(0xEE, 0xF0, 0xF5);
            baseTop = new Vector4(lTop.R / 255f, lTop.G / 255f, lTop.B / 255f, aTop);
            baseMid = Vector4.Lerp(baseTop, new Vector4(lBot.R / 255f, lBot.G / 255f, lBot.B / 255f, aBot), 0.48f);
            baseBot = new Vector4(lBot.R / 255f, lBot.G / 255f, lBot.B / 255f, aBot);
        }

        // Animated GPU Aura Orbs (rendered inside SceneRT so every glass lens refracts them!)
        double t = (_manager.Settings.AnimatedBackground && !SpringScheduler.ShouldReduceMotion)
            ? _auraClock.Elapsed.TotalSeconds
            : 0.0;

        float orb1Intensity = effectiveDark ? 0.48f : 0.22f;
        float orb2Intensity = effectiveDark ? 0.42f : 0.19f;
        float orb3Intensity = effectiveDark ? 0.30f : 0.14f;

        Vector3 orb1Col = new(palette.Orb1.R / 255f, palette.Orb1.G / 255f, palette.Orb1.B / 255f);
        Vector3 orb2Col = new(palette.Orb2.R / 255f, palette.Orb2.G / 255f, palette.Orb2.B / 255f);
        Vector3 orb3Col = Vector3.Clamp((orb1Col + orb2Col) * 0.5f + new Vector3(0.09f), Vector3.Zero, Vector3.One);

        var scene = new SceneRenderParameters
        {
            WidthDip = (float)wDip,
            HeightDip = (float)hDip,
            TimeSec = (float)t,
            IsDebugScene = false,
            IsDarkTheme = effectiveDark,
            BaseTop = baseTop,
            BaseMid = baseMid,
            BaseBot = baseBot,
            ShowAuraOrbs = palette.ShowOrbs,
            Orb1Geom = new Vector4(
                110f + (float)(Math.Sin(t * 0.52) * 96.0 + 26.0),
                90f + (float)(Math.Cos(t * 0.39) * 76.0 + 18.0),
                235f * (float)(1.0 + Math.Sin(t * 0.46) * 0.12),
                orb1Intensity),
            Orb1Color = orb1Col,
            Orb2Geom = new Vector4(
                320f + (float)(Math.Cos(t * 0.45) * 92.0 - 22.0),
                580f + (float)(Math.Sin(t * 0.56) * 86.0 - 16.0),
                215f * (float)(1.0 + Math.Cos(t * 0.41) * 0.11),
                orb2Intensity),
            Orb2Color = orb2Col,
            Orb3Geom = new Vector4(
                220f + (float)(Math.Sin(t * 0.36 + 1.1) * 112.0),
                340f + (float)(Math.Sin(t * 0.72) * 74.0),
                175f * (float)(1.0 + Math.Sin(t * 0.58 + 0.7) * 0.14),
                orb3Intensity),
            Orb3Color = orb3Col,
            Patch0 = new SceneBackingPatch { CornerRadius = -1f },
            Patch1 = new SceneBackingPatch { CornerRadius = -1f },
            Patch2 = new SceneBackingPatch { CornerRadius = -1f },
            Patch3 = new SceneBackingPatch { CornerRadius = -1f }
        };

        // Populate ListeningModeVisualizer waves & linear-RGB coupled glass lighting
        bool mainVisible = MainViewContainer.Visibility == Visibility.Visible && MainViewContainer.Opacity > 0.02;
        if (mainVisible)
        {
            _modeVisualizer.PopulateScene(ref scene, HeroImage, WindowRootGrid, effectiveDark, GlassViewport.Lighting);
        }

        // Scale glass surface opacity smoothly with Clear/Tinted look & user's GlassOpacity slider
        float glassSurfaceScale = useAcrylic
            ? (isClear ? (float)(0.82 - glassTransparency * 0.42) : (float)(1.25 - glassTransparency * 0.50))
            : 1.0f;

        // TransformToAncestor(WindowRootGrid) ALREADY includes MainSlide.X!
        // Adding MainSlide.X a second time caused GPU glass controls to lag/fly in from the side when returning from Settings.
        int count = 0;
        if (mainVisible)
        {
            float hostOpacity = (float)Math.Clamp(MainViewContainer.Opacity, 0.0, 1.0);
            const float slideX = 0f;
            Vector3 neutralGlassTint = effectiveDark ? new Vector3(0.14f, 0.15f, 0.19f) : new Vector3(0.95f, 0.96f, 0.99f);
            Vector3 quietCardTint = isDark ? new Vector3(0.14f, 0.15f, 0.18f) : new Vector3(0.98f, 0.98f, 1.00f);
            Vector3 accentVec = new(accent.R / 255f, accent.G / 255f, accent.B / 255f);

            // 1. Quiet grouped controls card (flat calm translucent iOS 26 card)
            if (ConnectedPanel.Visibility == Visibility.Visible &&
                TryGetElementRect(AdditionalControlsCard, slideX, out Rect cardRect))
            {
                float cardTintAlpha = effectiveDark
                    ? (useAcrylic ? Math.Clamp(0.14f * glassSurfaceScale, 0.07f, 0.24f) : 0.30f)
                    : (useAcrylic ? Math.Clamp(0.52f * glassSurfaceScale, 0.26f, 0.72f) : 0.80f);
                _gpuElements[count++] = new GlassElementDescriptor
                {
                    X = (float)cardRect.X,
                    Y = (float)cardRect.Y,
                    Width = (float)cardRect.Width,
                    Height = (float)cardRect.Height,
                    CornerRadius = 20f,
                    Opacity = hostOpacity,
                    TintRgb = quietCardTint,
                    Material = GlassMaterialParameters.QuietCard with { TintOpacity = cardTintAlpha }
                };
            }

            // 2 & 3. ListeningModeBar: flat translucent glass platter + crisp flat active pill with diagonal rim
            if (ConnectedPanel.Visibility == Visibility.Visible &&
                ModeBar.Visibility == Visibility.Visible &&
                ModeBar.TryGetGlassState(WindowRootGrid, out var modeGlass))
            {
                float trackAlpha = effectiveDark
                    ? (useAcrylic ? Math.Clamp(0.22f * glassSurfaceScale, 0.10f, 0.36f) : 0.34f)
                    : (useAcrylic ? Math.Clamp(0.30f * glassSurfaceScale, 0.14f, 0.44f) : 0.36f);
                _gpuElements[count++] = new GlassElementDescriptor
                {
                    X = (float)modeGlass.TrackRect.X + slideX,
                    Y = (float)modeGlass.TrackRect.Y,
                    Width = (float)modeGlass.TrackRect.Width,
                    Height = (float)modeGlass.TrackRect.Height,
                    CornerRadius = (float)(modeGlass.TrackRect.Height * 0.5),
                    Opacity = hostOpacity * modeGlass.TrackOpacity,
                    TintRgb = effectiveDark ? new Vector3(0.09f, 0.10f, 0.13f) : new Vector3(0.92f, 0.93f, 0.97f),
                    Material = GlassMaterialParameters.ModeTrack with { TintOpacity = trackAlpha }
                };

                if (modeGlass.HasCapsule)
                {
                    // Flat vivid iOS 26 active capsule that clarifies subtly during motion/press.
                    // For adaptive White accent on dark backgrounds, boost TintOpacity to 0.97 so it reads
                    // as crisp luminous Apple Studio White rather than muddy grey over dark Obsidian.
                    bool isWhiteOnDark = effectiveDark && ThemeService.IsWhiteAccent(_manager.Settings.AccentColorHex);
                    float motionFluidity = Math.Clamp((modeGlass.StretchX - 1.0f) * 6.0f + modeGlass.PressDepth * 0.65f, 0f, 1f);
                    var capMat = GlassMaterialParameters.ModeCapsule with
                    {
                        TintOpacity = isWhiteOnDark
                            ? (0.97f - motionFluidity * 0.14f)
                            : (0.86f - motionFluidity * 0.28f),
                        MaxRefractionOffsetDip = 2.4f + motionFluidity * 2.2f
                    };

                    _gpuElements[count++] = new GlassElementDescriptor
                    {
                        X = (float)modeGlass.CapsuleRect.X + slideX,
                        Y = (float)modeGlass.CapsuleRect.Y,
                        Width = (float)modeGlass.CapsuleRect.Width,
                        Height = (float)modeGlass.CapsuleRect.Height,
                        CornerRadius = (float)(modeGlass.CapsuleRect.Height * 0.5),
                        StretchX = modeGlass.StretchX,
                        SquashY = modeGlass.SquashY,
                        Opacity = hostOpacity * modeGlass.Opacity * modeGlass.TrackOpacity,
                        PressDepth = modeGlass.PressDepth,
                        TintRgb = isWhiteOnDark ? Vector3.One : accentVec,
                        Material = capMat
                    };
                }
            }

            // 4. AppleVolumeSlider: flat Liquid Glass translucent housing synchronized 1:1 with slider spring expansion & rubber-band!
            if (ConnectedPanel.Visibility == Visibility.Visible &&
                VolumeSlider.TryGetGlassState(WindowRootGrid, out Rect volRect, out float volStretchX, out float volScaleY, out bool volDrag, out float volAlpha))
            {
                _gpuElements[count++] = new GlassElementDescriptor
                {
                    X = (float)volRect.X + slideX,
                    Y = (float)volRect.Y,
                    Width = (float)volRect.Width,
                    Height = (float)volRect.Height,
                    CornerRadius = (float)(volRect.Height * 0.5),
                    StretchX = volStretchX,
                    SquashY = volScaleY,
                    Opacity = hostOpacity * volAlpha,
                    PressDepth = volDrag ? 0.30f : 0f,
                    TintRgb = neutralGlassTint,
                    Material = GlassMaterialParameters.VolumeTrack with
                    {
                        TintOpacity = Math.Clamp(0.20f * glassSurfaceScale, 0.09f, 0.30f)
                    }
                };
            }

            // 6 & 7. Flat circular iOS 26 glass buttons for Settings & Close (matching reference circles!)
            var circleMat = GlassMaterialParameters.CircularButton with
            {
                TintOpacity = Math.Clamp(0.16f * glassSurfaceScale, 0.06f, 0.24f)
            };
            if (TryGetElementRect(SettingsButton, slideX, out Rect setRect))
            {
                float p = (float)Math.Clamp(_settingsBtnPress.Value, 0.0, 1.0);
                _gpuElements[count++] = new GlassElementDescriptor
                {
                    X = (float)setRect.X,
                    Y = (float)setRect.Y,
                    Width = (float)setRect.Width,
                    Height = (float)setRect.Height,
                    CornerRadius = (float)(setRect.Height * 0.5),
                    Opacity = hostOpacity,
                    PressDepth = p,
                    TintRgb = neutralGlassTint,
                    Material = circleMat
                };
            }

            if (CloseButton.Visibility == Visibility.Visible && TryGetElementRect(CloseButton, slideX, out Rect closeRect))
            {
                float p = (float)Math.Clamp(_closeBtnPress.Value, 0.0, 1.0);
                _gpuElements[count++] = new GlassElementDescriptor
                {
                    X = (float)closeRect.X,
                    Y = (float)closeRect.Y,
                    Width = (float)closeRect.Width,
                    Height = (float)closeRect.Height,
                    CornerRadius = (float)(closeRect.Height * 0.5),
                    Opacity = hostOpacity,
                    PressDepth = p,
                    TintRgb = neutralGlassTint,
                    Material = circleMat
                };
            }

            // 8-13. Flat iOS 26 Toggle Switches: colored backing patches in SceneRT + clean white -> glass thumbs
            if (ConnectedPanel.Visibility == Visibility.Visible)
            {
                if (_toggleConvAdapter.TryBuildGpuPrimitives(WindowRootGrid, effectiveDark, hostOpacity, slideX, out var p0, out var t0, out var g0))
                {
                    scene.Patch0 = p0;
                    _gpuElements[count++] = t0;
                    _gpuElements[count++] = g0;
                }
                if (_togglePersAdapter.TryBuildGpuPrimitives(WindowRootGrid, effectiveDark, hostOpacity, slideX, out var p1, out var t1, out var g1))
                {
                    scene.Patch1 = p1;
                    _gpuElements[count++] = t1;
                    _gpuElements[count++] = g1;
                }
                if (_toggleEarAdapter.TryBuildGpuPrimitives(WindowRootGrid, effectiveDark, hostOpacity, slideX, out var p2, out var t2, out var g2))
                {
                    scene.Patch2 = p2;
                    _gpuElements[count++] = t2;
                    _gpuElements[count++] = g2;
                }
            }
        }

        // Render active/hovered Equalizer Liquid Glass grab lenses directly through the D3D11 HLSL refraction engine!
        if (EqualizerContainer.Visibility == Visibility.Visible && EqualizerContainer.Opacity > 0.02)
        {
            float eqOpacity = (float)Math.Clamp(EqualizerContainer.Opacity, 0.0, 1.0);
            Span<EqGlassHandleDescriptor> eqHandles = stackalloc EqGlassHandleDescriptor[3];
            int eqCount = EqualizerPanel.TryGetGlassHandles(WindowRootGrid, eqHandles);
            var lensMat = GlassMaterialParameters.CircularButton with
            {
                TintOpacity = Math.Clamp(0.14f * glassSurfaceScale, 0.06f, 0.22f),
                MaxRefractionOffsetDip = 3.2f
            };
            for (int i = 0; i < eqCount && count < _gpuElements.Length; i++)
            {
                var h = eqHandles[i];
                _gpuElements[count++] = new GlassElementDescriptor
                {
                    X = (float)h.BoundsDip.X,
                    Y = (float)h.BoundsDip.Y,
                    Width = (float)h.BoundsDip.Width,
                    Height = (float)h.BoundsDip.Height,
                    CornerRadius = (float)(h.BoundsDip.Height * 0.5),
                    StretchX = h.StretchX,
                    SquashY = h.SquashY,
                    Opacity = eqOpacity * h.Opacity,
                    PressDepth = h.PressDepth,
                    TintRgb = h.TintRgb,
                    Material = lensMat
                };
            }
        }

        if (offscreenForDocs)
            return GlassViewport.RenderOffscreenForDocs(in scene, _gpuElements.AsSpan(0, count));
        else
            return GlassViewport.RenderFrame(in scene, _gpuElements.AsSpan(0, count));
    }

    private bool TryGetElementRect(FrameworkElement element, float slideOffsetX, out Rect rect)
    {
        rect = Rect.Empty;
        if (!element.IsVisible || element.ActualWidth < 4 || element.ActualHeight < 4)
            return false;
        try
        {
            GeneralTransform tx = element.TransformToAncestor(WindowRootGrid);
            Point p0 = tx.Transform(new Point(0, 0));
            Point p1 = tx.Transform(new Point(element.ActualWidth, element.ActualHeight));
            rect = new Rect(
                p0.X + slideOffsetX,
                p0.Y,
                Math.Max(1.0, p1.X - p0.X),
                Math.Max(1.0, p1.Y - p0.Y));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Color BlendLightPreview(Color orb, float whiteWeight)
    {
        float w = Math.Clamp(whiteWeight, 0f, 1f);
        return Color.FromRgb(
            (byte)(orb.R * (1f - w) + 246f * w),
            (byte)(orb.G * (1f - w) + 247f * w),
            (byte)(orb.B * (1f - w) + 251f * w));
    }

    /// <summary>
    /// Diagnostic-only helper invoked exclusively by --glass-debug --capture-proof to benchmark
    /// MainWindow's live GPU Liquid Glass + ListeningModeVisualizer pipeline across all 4 AirPods modes.
    /// </summary>
    internal (double AvgSubmitMs, int Width, int Height) CaptureMainWindowLiquidGlassProof(string outputDir)
    {
        GlassViewport.EnsureInitialized();
        UpdateHardwareGlassBindings();
        UpdateLayout();

        var modes = new (ListeningMode Mode, double SampleT, string FileName)[]
        {
            (ListeningMode.NoiseCancellation, 0.34, "main_01_noise_cancellation.png"),
            (ListeningMode.Transparency,      0.38, "main_02_transparency.png"),
            (ListeningMode.Adaptive,          0.55, "main_03_adaptive_audio.png"),
            (ListeningMode.Off,               0.30, "main_04_off.png")
        };

        int pxW = 0, pxH = 0;
        double sumMs = 0;
        int samples = 0;

        foreach (var (mode, sampleT, fileName) in modes)
        {
            var next = _manager.CurrentState with
            {
                ConfirmedListeningMode = mode,
                PendingListeningMode = null
            };
            RenderDeviceState(next);
            // Advance visualizer to peak wave visibility for capture
            int steps = Math.Max(1, (int)(sampleT / 0.016));
            for (int i = 0; i < steps; i++)
                RenderGpuGlassFrame(0.016);

            sumMs += GlassViewport.Renderer.LastFrameMs;
            samples++;

            byte[]? pixels = GlassViewport.Renderer.CaptureOutputBgraForDiagnosticProof(out pxW, out pxH);
            if (pixels is not null && pxW > 0 && pxH > 0)
            {
                var bmp = BitmapSource.Create(pxW, pxH, 96, 96, PixelFormats.Pbgra32, null, pixels, pxW * 4);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using var fs = File.Create(Path.Combine(outputDir, fileName));
                enc.Save(fs);
            }
        }

        // Steady-state 30-frame benchmark with all MainWindow glass elements active
        double benchSum = 0;
        const int benchFrames = 30;
        for (int i = 0; i < benchFrames; i++)
        {
            RenderGpuGlassFrame(0.016);
            benchSum += GlassViewport.Renderer.LastFrameMs;
        }
        return (benchSum / benchFrames, pxW, pxH);
    }

    internal void SnapNavigationForDocs(bool showSettings, bool showStyle, bool showEqualizer)
    {
        _isSettingsOpen = showSettings;
        _isStyleOpen = showStyle;
        _isEqualizerOpen = showEqualizer;
        _isSlideInFlight = false;

        MainViewContainer.Visibility = (!showSettings && !showStyle && !showEqualizer) ? Visibility.Visible : Visibility.Collapsed;
        MainViewContainer.Opacity = (!showSettings && !showStyle && !showEqualizer) ? 1.0 : 0.0;
        MainSlide.X = 0;

        SettingsContainer.Visibility = showSettings ? Visibility.Visible : Visibility.Collapsed;
        SettingsContainer.Opacity = showSettings ? 1.0 : 0.0;
        SettingsSlide.X = 0;
        if (showSettings) SettingsPanel.RefreshUI();

        StyleContainer.Visibility = showStyle ? Visibility.Visible : Visibility.Collapsed;
        StyleContainer.Opacity = showStyle ? 1.0 : 0.0;
        StyleSlide.X = 0;
        if (showStyle) StylePanel.RefreshUI();

        EqualizerContainer.Visibility = showEqualizer ? Visibility.Visible : Visibility.Collapsed;
        EqualizerContainer.Opacity = showEqualizer ? 1.0 : 0.0;
        EqualizerSlide.X = 0;
        if (showEqualizer) EqualizerPanel.RefreshUI(_manager.CurrentState, animate: false);

        UpdateLayout();
        RenderGpuGlassFrame(0.016);
    }

    internal void AdvanceModeVisualizerForDocs(ListeningMode mode, double elapsedSec)
    {
        var next = _manager.CurrentState with
        {
            ConfirmedListeningMode = mode,
            PendingListeningMode = null
        };
        RenderDeviceState(next);
        int steps = Math.Max(1, (int)(elapsedSec / 0.016));
        for (int i = 0; i < steps; i++)
            RenderGpuGlassFrame(0.016);
    }

    internal void SetModeAnimatedForDocs(ListeningMode mode)
    {
        var next = _manager.CurrentState with
        {
            ConfirmedListeningMode = mode,
            PendingListeningMode = null
        };
        RenderDeviceState(next);
    }

    internal void SetVolumeAnimatedForDocs(float level01)
    {
        VolumeSlider.SetState(level01, isMuted: level01 <= 0.005f, isAvailable: true);
    }

    internal void NavigateAnimatedForDocs(string view)
    {
        switch (view)
        {
            case "equalizer":
                NavigateToEqualizer(true, fromSettings: false);
                break;
            case "settings":
                if (_isEqualizerOpen) NavigateToEqualizer(false);
                if (_isStyleOpen) NavigateToStyle(false);
                NavigateToSettings(true);
                break;
            case "style":
                NavigateToStyle(true);
                break;
            default:
                if (_isEqualizerOpen) NavigateToEqualizer(false);
                if (_isStyleOpen) NavigateToStyle(false);
                if (_isSettingsOpen) NavigateToSettings(false);
                break;
        }
    }

    internal void StepAnimationForDocs(double dt)
    {
        // Step in two 60Hz sub-steps for exact 30fps video smoothness
        SpringScheduler.StepManualForDocs(dt * 0.5);
        SpringScheduler.StepManualForDocs(dt * 0.5);
        UpdateLayout();
        RenderGpuGlassFrame(dt, offscreenForDocs: true);
    }

    internal BitmapSource CaptureCompositeWindowForDocs(bool stepGpu = true)
    {
        GlassViewport.EnsureInitialized();
        UpdateHardwareGlassBindings();
        UpdateLayout();
        if (stepGpu)
            RenderGpuGlassFrame(0.016, offscreenForDocs: true);

        var dpi = VisualTreeHelper.GetDpi(WindowSurface);
        double wDip = WindowSurface.ActualWidth > 10 ? WindowSurface.ActualWidth : Width;
        double hDip = WindowSurface.ActualHeight > 10 ? WindowSurface.ActualHeight : Height;

        byte[]? gpuPixels = GlassViewport.IsHardwareActive
            ? GlassViewport.Renderer.CaptureOutputBgraForDiagnosticProof(out int gpuW, out int gpuH)
            : null;
        int outW = gpuPixels is not null ? GlassViewport.Renderer.PixelWidth : Math.Max(64, (int)Math.Round(wDip * dpi.DpiScaleX));
        int outH = gpuPixels is not null ? GlassViewport.Renderer.PixelHeight : Math.Max(64, (int)Math.Round(hDip * dpi.DpiScaleY));
        double effDpiX = outW / wDip * 96.0;
        double effDpiY = outH / hDip * 96.0;

        // Render crisp WPF foreground (text, icons, HeroImage, battery rings, subviews) without D3DImage
        var prevVis = GlassViewport.Visibility;
        GlassViewport.Visibility = Visibility.Hidden;
        WindowSurface.UpdateLayout();
        var wpfLayer = new RenderTargetBitmap(outW, outH, effDpiX, effDpiY, PixelFormats.Pbgra32);
        wpfLayer.Render(WindowSurface);
        GlassViewport.Visibility = prevVis;

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            double r = _manager.Settings.MacOsWindowStyle ? 22.0 : 10.0;
            var clip = new RectangleGeometry(new Rect(0, 0, wDip, hDip), r, r);
            dc.PushClip(clip);
            if (gpuPixels is not null)
            {
                var gpuBmp = BitmapSource.Create(outW, outH, effDpiX, effDpiY, PixelFormats.Pbgra32, null, gpuPixels, outW * 4);
                dc.DrawImage(gpuBmp, new Rect(0, 0, wDip, hDip));
            }
            dc.DrawImage(wpfLayer, new Rect(0, 0, wDip, hDip));
            // Crisp 0.8px Apple outer hairline rim
            dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)), 0.8), new Rect(0.4, 0.4, wDip - 0.8, hDip - 0.8), r, r);
            dc.Pop();
        }

        var finalBmp = new RenderTargetBitmap(outW, outH, effDpiX, effDpiY, PixelFormats.Pbgra32);
        finalBmp.Render(dv);
        finalBmp.Freeze();
        return finalBmp;
    }
}

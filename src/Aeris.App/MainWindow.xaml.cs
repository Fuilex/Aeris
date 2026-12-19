using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    private readonly SpringValue _rootScale = new(1.0, 0.90, 0.34);
    private readonly SpringValue _rootY = new(0.0, 0.92, 0.34);
    private readonly SpringValue _rootOpacity = new(1.0, 1.0, 0.22);
    private readonly SpringValue _heroScale = new(1.0, 0.84, 0.38);
    private readonly SpringValue _heroOpacity = new(1.0, 1.0, 0.26);
    private readonly SpringValue _controlsY = new(0.0, 0.92, 0.36);
    private readonly SpringValue _controlsOpacity = new(1.0, 1.0, 0.28);
    private readonly SpringValue _navProgress = new(0.0, 0.96, 0.32); // 0 = Main, 1 = Settings
    private readonly SpringValue _eqNavProgress = new(0.0, 0.96, 0.32); // 0 = Main, 1 = Equalizer

    private bool _isHidingToTray;
    private bool _isSettingsOpen;
    private bool _isEqualizerOpen;
    private bool _eqOpenedFromSettings;
    private bool _allowRealClose;
    private bool _isUpdatingUi;
    private string? _loadedHeroPath;
    private AirPodsModel _lastRenderedModel = AirPodsModel.Unknown;
    private CancellationTokenSource? _toastCts;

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
        SettingsPanel.AppearanceChanged += (_, _) => ApplyCurrentThemeAndBackdrop();
        SettingsPanel.LanguageChanged += (_, _) => RenderDeviceState(_manager.CurrentState);
        SettingsPanel.EqualizerRequested += (_, _) => NavigateToEqualizer(true, fromSettings: true);
        SettingsPanel.ReplayWelcomeRequested += (_, _) =>
        {
            NavigateToSettings(false);
            _showWelcomeAction?.Invoke();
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
        Closing += OnWindowClosing;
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

        ThemeService.Apply(_manager.Settings.Theme, _manager.Settings.EnableTransparency, _manager.Settings.BlurIntensity);
        WindowBackdropHelper.ApplyWindows11Acrylic(this, isDark, useAcrylic);
        NoiseOverlay.Visibility = useAcrylic ? Visibility.Visible : Visibility.Collapsed;
        ModeBar.RefreshTheme();
        VolumeSlider.RefreshTheme();
        EqualizerPanel.RefreshTheme();
        RenderDeviceState(_manager.CurrentState);
    }

    public void ShowFromTrayAnimated()
    {
        _isHidingToTray = false;

        if (!IsVisible)
        {
            WindowSurface.Opacity = 0;
            Show();
        }
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        WindowBackdropHelper.PositionAnchoredToTray(this, _anchorProvider(), 12);
        Topmost = true;
        Activate();
        Topmost = false;
        ApplyCurrentThemeAndBackdrop();

        if (SpringScheduler.ShouldReduceMotion)
        {
            _rootScale.SnapTo(1.0);
            _rootY.SnapTo(0);
            _heroScale.SnapTo(1.0);
            _heroOpacity.SnapTo(1.0);
            _controlsY.SnapTo(0);
            _controlsOpacity.SnapTo(1.0);
            _rootOpacity.SnapTo(0);
            _rootOpacity.SetTarget(1.0);
            return;
        }

        _rootScale.Configure(0.90, 0.34);
        _rootY.Configure(0.92, 0.34);
        _rootOpacity.Configure(1.0, 0.22);

        _rootScale.SnapTo(0.94);
        _rootY.SnapTo(16);
        _rootOpacity.SnapTo(0);
        _heroOpacity.SnapTo(0);
        _heroScale.SnapTo(0.94);
        _controlsY.SnapTo(10);
        _controlsOpacity.SnapTo(0);

        _rootScale.SetTarget(1.0);
        _rootY.SetTarget(0);
        _rootOpacity.SetTarget(1.0);

        // Staggered organic reveal matching Apple Control Center feel
        Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(35);
            if (_isHidingToTray) return;
            _heroOpacity.SetTarget(1.0);
            _heroScale.SetTarget(1.0);
            await Task.Delay(35);
            if (_isHidingToTray) return;
            _controlsY.SetTarget(0);
            _controlsOpacity.SetTarget(1.0);
        });
    }

    public void HideToTrayAnimated()
    {
        if (!IsVisible || _isHidingToTray) return;
        _isHidingToTray = true;

        if (SpringScheduler.ShouldReduceMotion)
        {
            _rootOpacity.Configure(1.0, 0.14);
            _rootOpacity.SetTarget(0);
            return;
        }

        _rootScale.Configure(0.98, 0.20);
        _rootY.Configure(0.98, 0.20);
        _rootOpacity.Configure(1.0, 0.16);
        _rootScale.SetTarget(0.95);
        _rootY.SetTarget(12);
        _rootOpacity.SetTarget(0);
    }

    public void ToggleFromTray()
    {
        if (IsVisible && !_isHidingToTray)
            HideToTrayAnimated();
        else
            ShowFromTrayAnimated();
    }

    public void OpenSettingsDirectly()
    {
        ShowFromTrayAnimated();
        NavigateToSettings(true);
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

        _navProgress.SetTarget(open ? 1.0 : 0.0);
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
        _rootScale.Updated = (v, _) => { RootScale.ScaleX = v; RootScale.ScaleY = v; };
        _rootY.Updated = (v, _) => RootTranslate.Y = v;
        _rootOpacity.Updated = (v, _) => WindowSurface.Opacity = Math.Clamp(v, 0, 1);
        _rootOpacity.Settled = () =>
        {
            if (_isHidingToTray && _rootOpacity.Target == 0)
            {
                _isHidingToTray = false;
                Hide();
            }
        };

        _heroScale.Updated = (v, _) => { HeroScale.ScaleX = v; HeroScale.ScaleY = v; };
        _heroOpacity.Updated = (v, _) => HeroImage.Opacity = Math.Clamp(v, 0, 1);
        _controlsY.Updated = (v, _) => ControlsTranslate.Y = v;
        _controlsOpacity.Updated = (v, _) => ControlsStack.Opacity = Math.Clamp(v, 0, 1);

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
    private void OnDriverNoticeClick(object sender, MouseButtonEventArgs e)
    {
        if (_manager.CurrentState.ServiceStatus == AerisServiceStatus.NativeGuard)
        {
            _manager.RetryServiceTakeover();
            ShowInlineFeedback(Loc.Current.DevRetrySent);
            return;
        }
        NavigateToSettings(true);
    }

    private async void OnConnectClick(object sender, RoutedEventArgs e) =>
        await _manager.ConnectOrOpenSettingsAsync();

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

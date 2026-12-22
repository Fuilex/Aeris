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

namespace Aeris.App.Views;

public partial class ConnectionPopupWindow : Window
{
    private readonly DispatcherTimer _dismissTimer;
    private readonly SpringValue _slideXSpring;
    private readonly CaseFrameSequencePlayer _casePlayer = new();

    private bool _isOtherDeviceMode;
    private bool _isConnectingToPc;
    private bool _isDismissing;
    private int _targetY;
    private int _offscreenX;

    public string? ExplicitFramesDir { get; set; }

    public event EventHandler? OpenMainRequested;
    public event EventHandler? ConnectToPcRequested;
    public event EventHandler? OtherDeviceDismissed;

    public bool IsShowingOtherDevicePrompt => IsVisible && !_isDismissing && _isOtherDeviceMode;

    public ConnectionPopupWindow()
    {
        InitializeComponent();

        SpringInteraction.AttachPressScale(BtnConnectToPc, 0.96);
        SpringInteraction.AttachPressScale(BtnLater, 0.96);
        SpringInteraction.AttachPressScale(BtnClosePopup, 0.90);

        // Native Win32 DWM compositor slide-in/out from the right edge:
        // zero Acrylic opacity flicker, zero WPF layout work, locked 60-240Hz!
        _slideXSpring = new SpringValue(0, dampingRatio: 0.86, response: 0.34)
        {
            Updated = (x, _) => WindowBackdropHelper.MoveWindowPixels(this, (int)Math.Round(x), _targetY),
            Settled = () =>
            {
                if (_isDismissing)
                {
                    _isDismissing = false;
                    _casePlayer.Stop();
                    Hide();
                }
            }
        };

        _dismissTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5.2) };
        _dismissTimer.Tick += (_, _) =>
        {
            _dismissTimer.Stop();
            Dismiss();
        };

        Closed += (_, _) =>
        {
            _casePlayer.Dispose();
            WindowBackdropHelper.ClearBackdropCache(this);
        };
    }

    public void ShowForDevice(
        AirPodsDeviceState state,
        DeviceAssetManager assets,
        AppThemePreference theme,
        bool enableTransparency,
        double glassOpacity,
        string? glassLook = null)
    {
        if (FullscreenDndDetector.ShouldSuppressPopup())
            return;

        _isOtherDeviceMode = false;
        _isConnectingToPc = false;
        _isDismissing = false;
        _dismissTimer.Stop();
        _dismissTimer.Interval = TimeSpan.FromSeconds(7.0);

        Width = 396;
        Height = 152;
        CardRoot.Cursor = Cursors.Hand;

        DeviceNameText.Text = state.FriendlyName;
        StatusText.Text = Loc.Current.StatusConnected;
        StatusDot.Fill = (Brush)Application.Current.Resources["BatteryGreenBrush"];

        BatteryPills.Visibility = Visibility.Visible;
        OtherDevicePanel.Visibility = Visibility.Collapsed;

        LoadHeroOrOpenAnimation(state, assets, animateOpen: true);
        BuildBatteryPills(state);
        PresentSlideIn(theme, enableTransparency, glassLook, glassOpacity);

        _dismissTimer.Start();
    }

    public void ShowCaseOpened(
        AirPodsDeviceState state,
        DeviceAssetManager assets,
        AppThemePreference theme,
        bool enableTransparency,
        double glassOpacity,
        string? glassLook = null,
        int durationSeconds = 12)
    {
        if (FullscreenDndDetector.ShouldSuppressPopup())
            return;

        _isOtherDeviceMode = false;
        _isConnectingToPc = false;
        _isDismissing = false;
        _dismissTimer.Stop();
        _dismissTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(durationSeconds, 3, 20));

        Width = 396;
        Height = 152;
        CardRoot.Cursor = Cursors.Hand;

        DeviceNameText.Text = state.FriendlyName;
        StatusText.Text = state.IsCaseLidStateInferred
            ? $"{Loc.Current.CaseOpenedStatus} (BLE)"
            : Loc.Current.CaseOpenedStatus;
        StatusDot.Fill = (Brush)Application.Current.Resources["AccentBrush"];

        BatteryPills.Visibility = Visibility.Visible;
        OtherDevicePanel.Visibility = Visibility.Collapsed;

        LoadHeroOrOpenAnimation(state, assets, animateOpen: true);
        BuildBatteryPills(state);
        PresentSlideIn(theme, enableTransparency, glassLook, glassOpacity);

        _dismissTimer.Start();
    }

    public void UpdateBatteryIfVisible(AirPodsDeviceState state)
    {
        if (!IsVisible || _isDismissing || _isOtherDeviceMode || !state.IsConnected)
            return;
        DeviceNameText.Text = state.FriendlyName;
        BuildBatteryPills(state);
    }

    public void ShowConnectedToOtherDevice(
        AirPodsDeviceState state,
        DeviceAssetManager assets,
        AppThemePreference theme,
        bool enableTransparency,
        double glassOpacity = 0.65,
        string? glassLook = null)
    {
        if (FullscreenDndDetector.ShouldSuppressPopup())
            return;

        var loc = Loc.Current;
        _isOtherDeviceMode = true;
        _isConnectingToPc = false;
        _isDismissing = false;
        _dismissTimer.Stop();
        _dismissTimer.Interval = TimeSpan.FromSeconds(10.0);

        Width = 418;
        Height = 176;
        CardRoot.Cursor = Cursors.Arrow;

        DeviceNameText.Text = state.FriendlyName;
        StatusText.Text = loc.OtherDeviceStatus;
        StatusDot.Fill = (Brush)Application.Current.Resources["BatteryAmberBrush"];
        TxtOtherDeviceQuestion.Text = loc.OtherDeviceQuestion;

        BtnConnectToPc.Content = loc.ConnectToPcButton;
        BtnConnectToPc.IsEnabled = true;
        BtnLater.Content = loc.LaterButton;
        BtnLater.IsEnabled = true;

        BatteryPills.Visibility = Visibility.Collapsed;
        OtherDevicePanel.Visibility = Visibility.Visible;

        LoadHeroOrOpenAnimation(state, assets, animateOpen: false);
        PresentSlideIn(theme, enableTransparency, glassLook, glassOpacity);

        _dismissTimer.Start();
    }

    public void SetConnectingState(bool connecting)
    {
        _isConnectingToPc = connecting;
        BtnConnectToPc.IsEnabled = !connecting;
        BtnConnectToPc.Content = connecting ? Loc.Current.ConnectingToPc : Loc.Current.ConnectToPcButton;
        if (connecting)
            _dismissTimer.Stop();
    }

    public void Dismiss()
    {
        _dismissTimer.Stop();
        _isConnectingToPc = false;
        if (!IsVisible || _isDismissing)
            return;

        if (SpringScheduler.ShouldReduceMotion)
        {
            _isDismissing = false;
            _casePlayer.Stop();
            Hide();
            return;
        }

        _casePlayer.Stop();
        _isDismissing = true;
        _slideXSpring.Configure(0.98, 0.22);
        _slideXSpring.SetTarget(_offscreenX);
    }

    private void PresentSlideIn(AppThemePreference theme, bool enableTransparency, string? glassLook, double glassOpacity)
    {
        bool wasVisible = IsVisible;
        new WindowInteropHelper(this).EnsureHandle();

        var (targetX, targetY, offscreenX) = WindowBackdropHelper.GetBottomRightSlideCoords(this, 18);
        _targetY = targetY;
        _offscreenX = offscreenX;

        bool isDark = ThemeService.ResolveIsDark(theme);
        bool isClear = ThemeService.ResolveGlassLookIsClear(glassLook);
        bool useAcrylic = enableTransparency && SystemAppearanceReader.IsSystemTransparencyEnabled();

        if (!wasVisible)
        {
            // Place cleanly just off the right monitor edge before showing so it never flashes in place
            int startX = SpringScheduler.ShouldReduceMotion ? targetX : offscreenX;
            WindowBackdropHelper.MoveWindowPixels(this, startX, targetY);
            Show();
            WindowBackdropHelper.ApplyWindows11Acrylic(this, isDark, useAcrylic, isClear, glassOpacity, forceReapply: true);

            if (SpringScheduler.ShouldReduceMotion)
            {
                _slideXSpring.SnapTo(targetX);
            }
            else
            {
                _slideXSpring.Configure(0.86, 0.34);
                _slideXSpring.SnapTo(offscreenX);
                _slideXSpring.SetTarget(targetX);
            }
        }
        else
        {
            WindowBackdropHelper.ApplyWindows11Acrylic(this, isDark, useAcrylic, isClear, glassOpacity);
            if (SpringScheduler.ShouldReduceMotion)
            {
                _slideXSpring.SnapTo(targetX);
            }
            else
            {
                _slideXSpring.Configure(0.88, 0.28);
                _slideXSpring.SetTarget(targetX);
            }
        }
    }

    internal void ShowDocsOpenFrame(string openDirectory, int frameIndex)
    {
        _casePlayer.Stop();
        HeroImage.Width = 166;
        HeroImage.Height = 179;
        HeroImage.Margin = new Thickness(-32, -31, -32, -32);
        _casePlayer.ShowStaticFrame(HeroImage, openDirectory, frameIndex);
    }

    private void LoadHeroOrOpenAnimation(AirPodsDeviceState state, DeviceAssetManager assets, bool animateOpen)
    {
        _casePlayer.Stop();

        if (animateOpen)
        {
            bool isKnown = state.IsPaired || state.IsConnected || state.ResolvedModel != AirPodsModel.Unknown;
            var roots = CaseAnimationResolver.BuildDefaultSearchRoots(explicitFramesDir: ExplicitFramesDir);
            var seq = CaseAnimationResolver.TryResolve(state.ResolvedModel, state.DetectedColor, isKnown, roots, requireReveal: false);

            if (seq is not null)
            {
                HeroImage.Width = 166;
                HeroImage.Height = 179;
                HeroImage.Margin = new Thickness(-32, -31, -32, -32);

                int openStaticFrame = Math.Min(CaseAnimationResolver.DefaultOpenStaticFrame, seq.OpenFrameCount - 1);
                int openLastFrame = seq.OpenFrameCount - 1;
                if (SpringScheduler.ShouldReduceMotion)
                {
                    if (_casePlayer.ShowStaticFrame(HeroImage, seq.OpenDirectory, openStaticFrame))
                        return;
                }
                else
                {
                    // Play full locked 60 fps Open/000..379 (6.33s open + 360 rotation) for all AirPods Pro generations
                    if (_casePlayer.Play(HeroImage, seq.OpenDirectory, 0, openLastFrame, fps: 60.0, showFirstFrameImmediately: true))
                        return;
                }
            }
        }

        HeroImage.ClearValue(WidthProperty);
        HeroImage.ClearValue(HeightProperty);
        HeroImage.Margin = new Thickness(0);
        LoadHeroImage(state, assets);
    }

    private void LoadHeroImage(AirPodsDeviceState state, DeviceAssetManager assets)
    {
        string? heroPath = assets.GetHeroImagePath(state.ResolvedModel, state.DetectedColor);
        if (!string.IsNullOrEmpty(heroPath) && System.IO.File.Exists(heroPath))
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(heroPath, UriKind.Absolute);
            bmp.DecodePixelWidth = 320;
            bmp.EndInit();
            bmp.Freeze();
            HeroImage.Source = bmp;
        }
    }

    private void BuildBatteryPills(AirPodsDeviceState state)
    {
        BatteryPills.Children.Clear();
        var caps = DeviceCapabilitiesService.GetCapabilities(state.ResolvedModel);
        var bat = state.Battery;

        if (caps.IsOverEarSingleBattery)
        {
            if (bat.SinglePercent.HasValue)
                BatteryPills.Children.Add(MakePill(Loc.Current.BatteryCharge, bat.SinglePercent.Value, bat.IsSingleCharging));
        }
        else
        {
            if (bat.LeftPercent.HasValue)
                BatteryPills.Children.Add(MakePill(Loc.Current.IsEn ? "L" : "Л", bat.LeftPercent.Value, bat.IsLeftCharging));
            if (bat.RightPercent.HasValue)
                BatteryPills.Children.Add(MakePill(Loc.Current.IsEn ? "R" : "П", bat.RightPercent.Value, bat.IsRightCharging));
            if (bat.EffectiveCasePercent.HasValue)
                BatteryPills.Children.Add(MakePill(Loc.Current.BatteryCase, bat.EffectiveCasePercent.Value, bat.IsCaseCharging));
        }
    }

    private static Border MakePill(string label, int percent, bool isCharging)
    {
        var green = (Brush)Application.Current.Resources["BatteryGreenBrush"];
        var amber = (Brush)Application.Current.Resources["BatteryAmberBrush"];
        var red = (Brush)Application.Current.Resources["BatteryRedBrush"];
        var dotColor = isCharging ? green : percent <= 10 ? red : percent <= 20 ? amber : green;

        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = dotColor,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        sp.Children.Add(new TextBlock
        {
            Text = $"{label} {percent}%",
            FontFamily = (FontFamily)Application.Current.Resources["AerisTextFont"],
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)Application.Current.Resources["PrimaryTextBrush"]
        });

        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["SurfaceMutedBrush"],
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 6, 4),
            Child = sp
        };
    }

    private void OnMouseEnter(object sender, MouseEventArgs e) => _dismissTimer.Stop();

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (IsVisible && !_isConnectingToPc && !_isDismissing)
            _dismissTimer.Start();
    }

    private void OnCardClicked(object sender, MouseButtonEventArgs e)
    {
        if (_isOtherDeviceMode)
            return;
        Dismiss();
        OpenMainRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnConnectToPcClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_isConnectingToPc) return;
        SetConnectingState(true);
        ConnectToPcRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnLaterClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Dismiss();
        OtherDeviceDismissed?.Invoke(this, EventArgs.Empty);
    }

    private void OnCloseButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        bool wasOther = _isOtherDeviceMode;
        Dismiss();
        if (wasOther)
            OtherDeviceDismissed?.Invoke(this, EventArgs.Empty);
    }
}

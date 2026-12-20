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
using Aeris.Core.Services;
using Aeris.Windows.Services;

namespace Aeris.App.Views;

public partial class ConnectionPopupWindow : Window
{
    private readonly DispatcherTimer _dismissTimer;
    private bool _isOtherDeviceMode;
    private bool _isConnectingToPc;

    public event EventHandler? OpenMainRequested;
    public event EventHandler? ConnectToPcRequested;
    public event EventHandler? OtherDeviceDismissed;

    public bool IsShowingOtherDevicePrompt => IsVisible && _isOtherDeviceMode;

    public ConnectionPopupWindow()
    {
        InitializeComponent();

        SpringInteraction.AttachPressScale(BtnConnectToPc, 0.96);
        SpringInteraction.AttachPressScale(BtnLater, 0.96);
        SpringInteraction.AttachPressScale(BtnClosePopup, 0.90);

        _dismissTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5.2) };
        _dismissTimer.Tick += (_, _) =>
        {
            _dismissTimer.Stop();
            Dismiss();
        };

        SourceInitialized += (_, _) =>
        {
            WindowBackdropHelper.PositionBottomRightOnPrimary(this, 18);
        };
    }

    public void ShowForDevice(
        AirPodsDeviceState state,
        DeviceAssetManager assets,
        AppThemePreference theme,
        bool enableTransparency,
        double blurIntensity)
    {
        if (FullscreenDndDetector.ShouldSuppressPopup())
            return;

        _isOtherDeviceMode = false;
        _isConnectingToPc = false;
        _dismissTimer.Stop();
        _dismissTimer.Interval = TimeSpan.FromSeconds(5.2);

        Width = 396;
        Height = 152;
        CardRoot.Cursor = Cursors.Hand;

        DeviceNameText.Text = state.FriendlyName;
        StatusText.Text = Loc.Current.StatusConnected;
        StatusDot.Fill = (Brush)Application.Current.Resources["BatteryGreenBrush"];

        BatteryPills.Visibility = Visibility.Visible;
        OtherDevicePanel.Visibility = Visibility.Collapsed;

        LoadHeroImage(state, assets);
        BuildBatteryPills(state);
        PresentPopup(theme, enableTransparency);

        _dismissTimer.Start();
    }

    public void ShowConnectedToOtherDevice(
        AirPodsDeviceState state,
        DeviceAssetManager assets,
        AppThemePreference theme,
        bool enableTransparency)
    {
        if (FullscreenDndDetector.ShouldSuppressPopup())
            return;

        var loc = Loc.Current;
        _isOtherDeviceMode = true;
        _isConnectingToPc = false;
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

        LoadHeroImage(state, assets);
        PresentPopup(theme, enableTransparency);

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
        if (IsVisible)
            Hide();
    }

    private void PresentPopup(AppThemePreference theme, bool enableTransparency)
    {
        if (!IsVisible)
            Show();

        bool isDark = ThemeService.ResolveIsDark(theme);
        bool useAcrylic = enableTransparency && SystemAppearanceReader.IsSystemTransparencyEnabled();
        WindowBackdropHelper.ApplyWindows11Acrylic(this, isDark, useAcrylic);
        WindowBackdropHelper.PositionBottomRightOnPrimary(this, 18);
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
        if (IsVisible && !_isConnectingToPc)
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

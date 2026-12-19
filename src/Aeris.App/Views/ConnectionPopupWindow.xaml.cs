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
    private readonly SpringValue _scaleSpring;
    private readonly SpringValue _ySpring;
    private readonly SpringValue _opacitySpring;
    private readonly SpringValue _heroOpacity;
    private readonly SpringValue _heroScale;
    private readonly SpringValue _infoOpacity;
    private readonly DispatcherTimer _dismissTimer;
    private bool _isClosing;

    public event EventHandler? OpenMainRequested;

    public ConnectionPopupWindow()
    {
        InitializeComponent();

        _scaleSpring = new SpringValue(0.94, dampingRatio: 0.86, response: 0.34)
        {
            Updated = (v, _) => { RootScale.ScaleX = v; RootScale.ScaleY = v; }
        };
        _ySpring = new SpringValue(24, dampingRatio: 0.88, response: 0.36)
        {
            Updated = (v, _) => RootTranslate.Y = v
        };
        _opacitySpring = new SpringValue(0, dampingRatio: 1.0, response: 0.24)
        {
            Updated = (v, _) => CardRoot.Opacity = Math.Clamp(v, 0, 1),
            Settled = () =>
            {
                if (_isClosing && _opacitySpring?.Target == 0)
                {
                    _isClosing = false;
                    Hide();
                }
            }
        };
        _heroOpacity = new SpringValue(0, dampingRatio: 1.0, response: 0.28)
        {
            Updated = (v, _) => HeroImage.Opacity = Math.Clamp(v, 0, 1)
        };
        _heroScale = new SpringValue(0.88, dampingRatio: 0.80, response: 0.38)
        {
            Updated = (v, _) => { HeroScale.ScaleX = v; HeroScale.ScaleY = v; }
        };
        _infoOpacity = new SpringValue(0, dampingRatio: 1.0, response: 0.30)
        {
            Updated = (v, _) => InfoPanel.Opacity = Math.Clamp(v, 0, 1)
        };

        _dismissTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5.2) };
        _dismissTimer.Tick += (_, _) =>
        {
            _dismissTimer.Stop();
            DismissAnimated();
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

        _isClosing = false;
        _dismissTimer.Stop();

        DeviceNameText.Text = state.FriendlyName;
        StatusText.Text = Loc.Current.StatusConnected;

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

        BuildBatteryPills(state);

        if (!IsVisible)
        {
            Opacity = 1;
            CardRoot.Opacity = 0;
            Show();
        }

        bool isDark = ThemeService.ResolveIsDark(theme);
        bool useAcrylic = enableTransparency && SystemAppearanceReader.IsSystemTransparencyEnabled();
        WindowBackdropHelper.ApplyWindows11Acrylic(this, isDark, useAcrylic);
        WindowBackdropHelper.PositionBottomRightOnPrimary(this, 18);

        if (SpringScheduler.ShouldReduceMotion)
        {
            _scaleSpring.SnapTo(1.0);
            _ySpring.SnapTo(0);
            _heroScale.SnapTo(1.0);
            _heroOpacity.SnapTo(1.0);
            _infoOpacity.SnapTo(1.0);
            _opacitySpring.SnapTo(0);
            _opacitySpring.SetTarget(1.0);
        }
        else
        {
            _scaleSpring.SnapTo(0.94);
            _ySpring.SnapTo(24);
            _opacitySpring.SnapTo(0);
            _heroOpacity.SnapTo(0);
            _heroScale.SnapTo(0.88);
            _infoOpacity.SnapTo(0);

            _scaleSpring.SetTarget(1.0);
            _ySpring.SetTarget(0);
            _opacitySpring.SetTarget(1.0);

            Dispatcher.BeginInvoke(async () =>
            {
                await Task.Delay(55);
                if (_isClosing) return;
                _heroOpacity.SetTarget(1.0);
                _heroScale.SetTarget(1.0);
                await Task.Delay(45);
                if (_isClosing) return;
                _infoOpacity.SetTarget(1.0);
            });
        }

        _dismissTimer.Start();
    }

    public void DismissAnimated()
    {
        if (!IsVisible || _isClosing) return;
        _isClosing = true;
        _dismissTimer.Stop();

        if (SpringScheduler.ShouldReduceMotion)
        {
            _opacitySpring.SetTarget(0);
            return;
        }

        _scaleSpring.Configure(0.96, 0.22);
        _ySpring.Configure(0.96, 0.22);
        _opacitySpring.Configure(1.0, 0.16);
        _scaleSpring.SetTarget(0.95);
        _ySpring.SetTarget(18);
        _opacitySpring.SetTarget(0);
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
        if (!_isClosing) _dismissTimer.Start();
    }

    private void OnCardClicked(object sender, MouseButtonEventArgs e)
    {
        DismissAnimated();
        OpenMainRequested?.Invoke(this, EventArgs.Empty);
    }
}

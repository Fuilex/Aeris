using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Aeris.App.DesignSystem;
using Aeris.App.Interop;
using Aeris.App.Localization;
using Aeris.Core.Models;
using Aeris.Windows.Services;

namespace Aeris.App.Views;

public partial class TrayMenuWindow : Window
{
    public event EventHandler? OpenMainRequested;
    public event EventHandler<ListeningMode>? ModeSelected;
    public event EventHandler<string>? PairSelected;
    public event EventHandler? ConnectToggleRequested;
    public event EventHandler? StyleRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? ExitRequested;

    public TrayMenuWindow()
    {
        InitializeComponent();
        Closed += (_, _) => WindowBackdropHelper.ClearBackdropCache(this);
    }

    public void ShowAtCursor(
        TrayMenuModel model,
        AppThemePreference theme,
        bool enableTransparency,
        string? glassLook = null,
        double glassOpacity = 0.65)
    {
        bool en = model.Language == "en";
        var loc = Loc.Current;

        TxtDeviceName.Text = model.DeviceName;
        TxtBatterySummary.Text = string.IsNullOrWhiteSpace(model.BatterySummary)
            ? (model.IsConnected ? loc.StatusConnected : loc.StatusDisconnected)
            : model.BatterySummary;
        HeaderDot.Fill = (Brush)Application.Current.Resources[model.IsConnected ? "BatteryGreenBrush" : "TertiaryTextBrush"];

        LblOpenMain.Text = en ? "Open Aeris" : "Открыть Aeris";
        LblConnectToggle.Text = model.IsConnected
            ? (en ? "Bluetooth Settings…" : "Настройки Bluetooth…")
            : (en ? "Connect" : "Подключить");
        LblStyle.Text = en ? "Style…" : "Стиль…";
        LblSettings.Text = en ? "Settings…" : "Настройки…";
        LblQuit.Text = en ? "Quit Aeris" : "Выйти";

        PairsList.Children.Clear();
        if (model.KnownPairs is { Count: > 1 })
        {
            TxtPairsHeader.Text = en ? "DEVICES" : "УСТРОЙСТВА";
            PairsSection.Visibility = Visibility.Visible;
            foreach (var pair in model.KnownPairs)
            {
                PairsList.Children.Add(BuildPairItem(pair));
            }
        }
        else
        {
            PairsSection.Visibility = Visibility.Collapsed;
        }

        ModesList.Children.Clear();
        if (model.IsConnected && model.AvailableModes.Count > 0)
        {
            TxtModesHeader.Text = en ? "LISTENING MODE" : "РЕЖИМ ПРОСЛУШИВАНИЯ";
            ModesSection.Visibility = Visibility.Visible;

            foreach (var mode in model.AvailableModes)
            {
                ModesList.Children.Add(BuildModeItem(mode, model.ActiveMode == mode, model.CanControlModes));
            }
        }
        else
        {
            ModesSection.Visibility = Visibility.Collapsed;
        }

        new WindowInteropHelper(this).EnsureHandle();
        UpdateLayout();

        bool isDark = ThemeService.ResolveIsDark(theme);
        bool isClear = ThemeService.ResolveGlassLookIsClear(glassLook);
        bool useAcrylic = enableTransparency && SystemAppearanceReader.IsSystemTransparencyEnabled();

        bool wasVisible = IsVisible;
        WindowBackdropHelper.PositionMenuAtCursor(this, 10);
        if (!wasVisible)
            Show();

        _ = RefreshMiniPlayerAsync();

        // Re-clamp once ActualHeight is finalized after SizeToContent pass
        UpdateLayout();
        WindowBackdropHelper.PositionMenuAtCursor(this, 10);
        WindowBackdropHelper.ApplyWindows11Acrylic(this, isDark, useAcrylic, isClear, glassOpacity, forceReapply: !wasVisible);
        WindowBackdropHelper.DismissTrayOverflowAndActivate(this);
        Activate();
    }

    private Button BuildModeItem(ListeningMode mode, bool isActive, bool isEnabled)
    {
        var grid = new Grid();
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        string iconKey = mode switch
        {
            ListeningMode.Off => "IconModeOff",
            ListeningMode.Transparency => "IconModeTransparency",
            ListeningMode.Adaptive => "IconModeAdaptive",
            ListeningMode.NoiseCancellation => "IconModeAnc",
            _ => "IconModeOff"
        };

        var icon = new Path
        {
            Data = (Geometry)Application.Current.Resources[iconKey],
            Fill = (Brush)Application.Current.Resources[isActive ? "AccentBrush" : "SecondaryTextBrush"],
            Width = 15,
            Height = 15,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        left.Children.Add(icon);

        left.Children.Add(new TextBlock
        {
            Text = Loc.Current.FormatModeLabel(mode),
            FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (Brush)Application.Current.Resources["PrimaryTextBrush"],
            VerticalAlignment = VerticalAlignment.Center
        });
        grid.Children.Add(left);

        if (isActive)
        {
            grid.Children.Add(new Path
            {
                Data = Geometry.Parse("M 2,6.5 L 5.2,9.8 L 11.5,3"),
                Stroke = (Brush)Application.Current.Resources["AccentBrush"],
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 11,
                Height = 11,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var btn = new Button
        {
            Style = (Style)Resources["TrayMenuItemButtonStyle"],
            IsEnabled = isEnabled,
            Content = grid
        };
        btn.Click += (_, _) =>
        {
            Hide();
            ModeSelected?.Invoke(this, mode);
        };
        return btn;
    }

    private Button BuildPairItem(KnownPairSummary pair)
    {
        var grid = new Grid();
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = (Brush)Application.Current.Resources[pair.IsConnected ? "BatteryGreenBrush" : "TertiaryTextBrush"],
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        left.Children.Add(new TextBlock
        {
            Text = pair.DisplayName,
            FontWeight = pair.IsSelected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (Brush)Application.Current.Resources["PrimaryTextBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 158,
            VerticalAlignment = VerticalAlignment.Center
        });
        grid.Children.Add(left);

        if (pair.IsSelected)
        {
            grid.Children.Add(new Path
            {
                Data = Geometry.Parse("M 2,6.5 L 5.2,9.8 L 11.5,3"),
                Stroke = (Brush)Application.Current.Resources["AccentBrush"],
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 11,
                Height = 11,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var btn = new Button
        {
            Style = (Style)Resources["TrayMenuItemButtonStyle"],
            Content = grid
        };
        btn.Click += (_, _) =>
        {
            Hide();
            PairSelected?.Invoke(this, pair.BluetoothAddress);
        };
        return btn;
    }

    private void OnMenuDeactivated(object? sender, EventArgs e)
    {
        if (IsVisible)
            Hide();
    }

    private void OnMenuKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    private void OnOpenMainClick(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenMainRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnConnectToggleClick(object sender, RoutedEventArgs e)
    {
        Hide();
        ConnectToggleRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnStyleClick(object sender, RoutedEventArgs e)
    {
        Hide();
        StyleRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        Hide();
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnQuitClick(object sender, RoutedEventArgs e)
    {
        Hide();
        ExitRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task RefreshMiniPlayerAsync()
    {
        try
        {
            var info = await NowPlayingMediaService.GetCurrentAsync();
            Dispatcher.Invoke(() =>
            {
                if (!info.HasActiveSession)
                {
                    MiniPlayerSection.Visibility = Visibility.Collapsed;
                    return;
                }
                TxtMiniTrack.Text = info.Title;
                TxtMiniArtist.Text = info.Artist;
                MiniPlayPauseIcon.Data = (Geometry)Application.Current.Resources[info.IsPlaying ? "IconPause" : "IconPlay"];
                BtnMiniPrev.IsEnabled = info.CanPrevious;
                BtnMiniNext.IsEnabled = info.CanNext;
                MiniPlayerSection.Visibility = Visibility.Visible;
            });
        }
        catch { }
    }

    private async void OnMiniPrevClick(object sender, RoutedEventArgs e)
    {
        await NowPlayingMediaService.PreviousTrackAsync();
        await RefreshMiniPlayerAsync();
    }

    private async void OnMiniPlayPauseClick(object sender, RoutedEventArgs e)
    {
        await NowPlayingMediaService.TogglePlayPauseAsync();
        await RefreshMiniPlayerAsync();
    }

    private async void OnMiniNextClick(object sender, RoutedEventArgs e)
    {
        await NowPlayingMediaService.NextTrackAsync();
        await RefreshMiniPlayerAsync();
    }
}

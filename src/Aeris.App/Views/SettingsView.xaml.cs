using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Aeris.App.DesignSystem;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.Core.Models;
using Aeris.Windows.Services;

namespace Aeris.App.Views;

public partial class SettingsView : UserControl
{
    private static readonly (string Key, Func<Loc, string> Label)[] BackgroundStylePresets =
    [
        (ThemeService.StyleAuroraBlue, l => l.StyleAuroraBlue),
        (ThemeService.StyleNorthern, l => l.StyleNorthern),
        (ThemeService.StyleTwilight, l => l.StyleTwilight),
        (ThemeService.StyleEmber, l => l.StyleEmber),
        (ThemeService.StylePureGlass, l => l.StylePureGlass)
    ];

    private static readonly (string Hex, string TooltipRu, string TooltipEn)[] AccentPresets =
    [
        ("#0A84FF", "Синий", "Blue"),
        ("#5E5CE6", "Индиго", "Indigo"),
        ("#BF5AF2", "Фиолетовый", "Purple"),
        ("#FF375F", "Розовый", "Pink"),
        ("#FF9F0A", "Оранжевый", "Orange"),
        ("#30D158", "Зелёный", "Green"),
        ("#32ADE6", "Бирюзовый", "Teal")
    ];

    private AirPodsManager? _manager;
    private bool _isLoading;

    public event EventHandler? BackRequested;
    public event EventHandler? AppearanceChanged;
    public event EventHandler? LanguageChanged;
    public event EventHandler? EqualizerRequested;
    public event EventHandler? ReplayWelcomeRequested;

    public SettingsView()
    {
        InitializeComponent();
        SpringInteraction.AttachPressScale(BackButton, 0.96);
    }

    public void Bind(AirPodsManager manager)
    {
        _manager = manager;
        RefreshUI();
    }

    public void RefreshUI()
    {
        if (_manager is null) return;
        _isLoading = true;
        try
        {
            var s = _manager.Settings;
            var loc = Loc.Current;
            loc.Language = s.Language;

            BackLabel.Text = loc.Back;
            TitleLabel.Text = loc.SettingsTitle;
            HdrGeneral.Text = loc.SectionGeneral;
            HdrAppearance.Text = loc.SectionAppearance;
            HdrHeadphones.Text = loc.SectionHeadphones;
            HdrNotifications.Text = loc.SectionNotifications;
            HdrAbout.Text = loc.SectionAbout;
            HdrDeveloper.Text = loc.SectionDeveloper;

            LblAutoStart.Text = loc.LaunchWithWindows;
            LblStartMinimized.Text = loc.StartMinimized;
            LblLanguage.Text = loc.LanguageLabel;
            LblTheme.Text = loc.ThemeLabel;

            LblTransparency.Text = loc.TransparencyLabel;
            LblBlur.Text = loc.BlurIntensityLabel;
            LblAnimatedBg.Text = loc.AnimatedBackgroundLabel;
            LblBgStyle.Text = loc.BackgroundStyleLabel;
            LblAccentColor.Text = loc.AccentColorLabel;
            LblReduceMotion.Text = loc.ReduceMotionLabel;
            LblPopup.Text = loc.ConnectionPopupLabel;
            LblModelOverride.Text = loc.ModelOverrideLabel;
            LblColorOverride.Text = loc.ColorOverrideLabel;
            BtnCustomAssets.Content = loc.OpenCustomAssets;
            BtnCustomIcons.Content = loc.OpenCustomIcons;

            LblAutoPause.Text = loc.AutoPauseLabel;
            LblAutoResume.Text = loc.AutoResumeLabel;
            LblAllowOff.Text = loc.AllowOffModeTitle;
            LblSettingsEqualizer.Text = loc.EqualizerTitle;
            LblHotkey.Text = loc.HotkeysLabel;
            TxtHotkeyValue.Text = s.Hotkeys.CycleListeningMode;

            LblNotifyConnect.Text = loc.NotifyConnect;
            LblNotifyOtherDevice.Text = loc.NotifyOtherDevice;
            LblNotifyLow.Text = loc.NotifyLowBattery;
            LblThreshold.Text = loc.LowBatteryThreshold;

            LblAboutName.Text = loc.AboutDeviceName;
            LblAboutModel.Text = loc.AboutModel;
            LblAboutHwId.Text = loc.AboutHardwareId;
            LblAboutFw.Text = loc.AboutFirmware;
            LblAboutControl.Text = loc.AboutControlStatus;
            BtnReplayWelcome.Content = loc.WelcomeReplayButton;

            LblDevExpand.Text = loc.DevExpandLabel;
            LblDevService.Text = loc.DevServiceLabel;
            LblDevAdapter.Text = loc.DevAdapterLabel;
            LblDevOrigDriver.Text = loc.DevOriginalDriverLabel;
            LblDevUsbIp.Text = loc.DevUsbIpLabel;
            LblDevAap.Text = loc.DevAapChannelLabel;
            BtnDevRetry.Content = loc.DevBtnRetry;
            BtnDevLogs.Content = loc.DevBtnLogs;
            BtnDevRecover.Content = loc.DevBtnRecover;

            ToggleAutoStart.IsChecked = s.AutoStart;
            ToggleStartMinimized.IsChecked = s.StartMinimized;
            ToggleTransparency.IsChecked = s.EnableTransparency;
            SliderBlur.Value = s.BlurIntensity;
            ToggleAnimatedBg.IsChecked = s.AnimatedBackground;
            ToggleReduceMotion.IsChecked = s.ReduceMotion;
            TogglePopup.IsChecked = s.ShowConnectionPopup;
            ToggleAutoPause.IsChecked = s.AutoPauseOnEarRemove;
            ToggleAutoResume.IsChecked = s.AutoResumeOnEarInsert;
            ToggleAllowOff.IsChecked = s.AllowOffModeInBar;
            ToggleNotifyConnect.IsChecked = s.NotifyOnConnect;
            ToggleNotifyOtherDevice.IsChecked = s.NotifyOnOtherDevice;
            ToggleNotifyLow.IsChecked = s.NotifyOnLowBattery;
            SliderThreshold.Value = s.LowBatteryThreshold;
            TxtThresholdVal.Text = $"{s.LowBatteryThreshold}%";

            ComboLanguage.SelectedIndex = s.Language == "en" ? 1 : 0;

            ComboTheme.Items.Clear();
            ComboTheme.Items.Add(new ComboBoxItem { Tag = AppThemePreference.System, Content = loc.ThemeSystem });
            ComboTheme.Items.Add(new ComboBoxItem { Tag = AppThemePreference.Light, Content = loc.ThemeLight });
            ComboTheme.Items.Add(new ComboBoxItem { Tag = AppThemePreference.Dark, Content = loc.ThemeDark });
            ComboTheme.SelectedIndex = (int)s.Theme;

            BuildAppearanceSelectors(s, loc);
            PopulateDeviceOverrides(s, loc);
            RefreshAboutSection(_manager.CurrentState);
        }
        finally
        {
            _isLoading = false;
        }
    }

    public void RefreshAboutSection(AirPodsDeviceState state)
    {
        var loc = Loc.Current;
        var caps = Aeris.Core.Services.DeviceCapabilitiesService.GetCapabilities(state.ResolvedModel);
        RowSettingsEqualizer.Visibility = caps.SupportsCustomEq ? Visibility.Visible : Visibility.Collapsed;
        DivSettingsEqualizer.Visibility = caps.SupportsCustomEq ? Visibility.Visible : Visibility.Collapsed;
        ValSettingsEqualizer.Text = state.CustomEq.IsCustom ? loc.EqualizerCustom : loc.EqualizerRecommended;

        ValAboutName.Text = state.FriendlyName;
        string modelText = AirPodsModelCatalog.GetInfo(state.ResolvedModel).DisplayName;
        if (!string.IsNullOrWhiteSpace(state.AppleModelNumber))
            modelText = $"{modelText} ({state.AppleModelNumber})";
        ValAboutModel.Text = modelText;

        ValAboutHwId.Text = state.VendorId.HasValue && state.ProductId.HasValue
            ? $"VID 0x{state.VendorId.Value:X4} • PID 0x{state.ProductId.Value:X4}"
            : "—";
        ValAboutFw.Text = string.IsNullOrWhiteSpace(state.FirmwareVersion) ? "—" : state.FirmwareVersion;

        ValAboutControl.Text = state.IsAdvancedControlAvailable
            ? loc.ControlStatusActive
            : state.ServiceStatus switch
            {
                AerisServiceStatus.Running => loc.ControlStatusReady,
                AerisServiceStatus.Starting => loc.ControlStatusStarting,
                AerisServiceStatus.RestartRequired => loc.ControlStatusRestart,
                AerisServiceStatus.NativeGuard => loc.ControlStatusGuard,
                _ => loc.ControlStatusInactive
            };

        if (_manager is not null)
        {
            var diag = _manager.GetServiceDiagnostics();
            ValDevService.Text = string.IsNullOrWhiteSpace(diag.ServiceDetail)
                ? loc.FormatServiceStatus(diag.ServiceStatus)
                : $"{loc.FormatServiceStatus(diag.ServiceStatus)} ({diag.ServiceDetail})";
            ValDevAdapter.Text = !string.IsNullOrWhiteSpace(diag.AdapterFriendlyName)
                ? diag.AdapterFriendlyName
                : (!string.IsNullOrWhiteSpace(diag.AdapterInstanceId) ? diag.AdapterInstanceId : "—");
            ValDevAdapter.ToolTip = diag.AdapterInstanceId;
            ValDevOrigDriver.Text = string.IsNullOrWhiteSpace(diag.OriginalDriverInf) ? "—" : diag.OriginalDriverInf;
            ValDevUsbIp.Text = diag.IsUsbIpInstalled ? loc.DevStatusInstalled : loc.DevStatusMissing;
            ValDevAap.Text = diag.IsAapChannelConnected
                ? loc.DevStatusConnected
                : string.IsNullOrWhiteSpace(diag.LastAapError)
                    ? loc.DevStatusDisconnected
                    : $"{loc.DevStatusDisconnected} ({diag.LastAapError})";
        }
    }

    private void PopulateDeviceOverrides(AppSettings s, Loc loc)
    {
        var addr = _manager?.CurrentState.BluetoothAddress ?? string.Empty;
        s.PerDeviceOverrides.TryGetValue(addr, out var ov);

        ComboModelOverride.Items.Clear();
        ComboModelOverride.Items.Add(new ComboBoxItem { Tag = null, Content = loc.AutoDetect });
        int selModelIdx = 0;
        for (int i = 0; i < AirPodsModelCatalog.All.Count; i++)
        {
            var info = AirPodsModelCatalog.All[i];
            ComboModelOverride.Items.Add(new ComboBoxItem { Tag = info.Model, Content = info.DisplayName });
            if (ov?.Model == info.Model) selModelIdx = i + 1;
        }
        ComboModelOverride.SelectedIndex = selModelIdx;

        ComboColorOverride.Items.Clear();
        ComboColorOverride.Items.Add(new ComboBoxItem { Tag = null, Content = loc.AutoDetect });
        var colors = Enum.GetValues<AirPodsColor>();
        int selColorIdx = 0;
        for (int i = 0; i < colors.Length; i++)
        {
            ComboColorOverride.Items.Add(new ComboBoxItem { Tag = colors[i], Content = AirPodsModelCatalog.GetColorDisplayName(colors[i], s.Language) });
            if (ov?.Color == colors[i]) selColorIdx = i + 1;
        }
        ComboColorOverride.SelectedIndex = selColorIdx;
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void OnOpenEqualizerClick(object sender, MouseButtonEventArgs e) => EqualizerRequested?.Invoke(this, EventArgs.Empty);
    private void OnReplayWelcomeClick(object sender, RoutedEventArgs e) => ReplayWelcomeRequested?.Invoke(this, EventArgs.Empty);

    private void OnAutoStartToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.AutoStart = ToggleAutoStart.IsChecked == true;
        AutoStartService.SetEnabled(_manager.Settings.AutoStart, _manager.Settings.StartMinimized);
        _manager.SaveSettings();
    }

    private void OnStartMinimizedToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.StartMinimized = ToggleStartMinimized.IsChecked == true;
        if (_manager.Settings.AutoStart)
            AutoStartService.SetEnabled(true, _manager.Settings.StartMinimized);
        _manager.SaveSettings();
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboLanguage.SelectedItem is ComboBoxItem item && item.Tag is string lang)
        {
            _manager.Settings.Language = lang;
            _manager.SaveSettings();
            Loc.Current.Language = lang;
            RefreshUI();
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboTheme.SelectedItem is ComboBoxItem item && item.Tag is AppThemePreference pref)
        {
            _manager.Settings.Theme = pref;
            _manager.SaveSettings();
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnTransparencyToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.EnableTransparency = ToggleTransparency.IsChecked == true;
        _manager.SaveSettings();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnBlurChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.BlurIntensity = e.NewValue;
        _manager.SaveSettings();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnAnimatedBgToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.AnimatedBackground = ToggleAnimatedBg.IsChecked == true;
        _manager.SaveSettings();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void BuildAppearanceSelectors(AppSettings s, Loc loc)
    {
        bool isDark = ThemeService.ResolveIsDark(s.Theme);
        string activeStyle = string.IsNullOrWhiteSpace(s.BackgroundStyle)
            ? ThemeService.StyleAuroraBlue
            : s.BackgroundStyle.Trim().ToLowerInvariant();
        string curAccent = string.IsNullOrWhiteSpace(s.AccentColorHex) ? "#0A84FF" : s.AccentColorHex;
        Color accentCol = ThemeService.TryParseHexColor(curAccent, out Color ac) ? ac : Color.FromRgb(0x0A, 0x84, 0xFF);

        // 1. Curated Studio Aura Preview Tiles (no ugly double-rings or raw hex boxes)
        BgStyleGrid.Children.Clear();
        foreach (var preset in BackgroundStylePresets)
        {
            bool selected = string.Equals(activeStyle, preset.Key, StringComparison.OrdinalIgnoreCase);
            var palette = ThemeService.GetAuraPalette(preset.Key, curAccent, isDark);
            string title = preset.Label(loc);

            var tile = CreateStylePreviewTile(palette, accentCol, title, selected, () =>
            {
                if (_manager is null) return;
                _manager.Settings.BackgroundStyle = preset.Key;
                _manager.Settings.BackgroundTintHex = string.Empty;
                _manager.SaveSettings();
                BuildAppearanceSelectors(_manager.Settings, Loc.Current);
                AppearanceChanged?.Invoke(this, EventArgs.Empty);
            });
            BgStyleGrid.Children.Add(tile);
        }

        // 2. macOS System Settings-style Minimal Accent Dots (single sleek circle + crisp white inner dot)
        AccentSwatchesPanel.Children.Clear();
        for (int i = 0; i < AccentPresets.Length; i++)
        {
            var p = AccentPresets[i];
            bool selected = string.Equals(curAccent, p.Hex, StringComparison.OrdinalIgnoreCase);
            var color = (Color)ColorConverter.ConvertFromString(p.Hex);
            var dot = CreateAccentDot(color, selected, loc.IsEn ? p.TooltipEn : p.TooltipRu, isLast: i == AccentPresets.Length - 1, () =>
            {
                if (_manager is null) return;
                _manager.Settings.AccentColorHex = p.Hex;
                _manager.SaveSettings();
                BuildAppearanceSelectors(_manager.Settings, Loc.Current);
                AppearanceChanged?.Invoke(this, EventArgs.Empty);
            });
            AccentSwatchesPanel.Children.Add(dot);
        }
    }

    private static StackPanel CreateStylePreviewTile(AuraPalette palette, Color accentCol, string label, bool selected, Action onClick)
    {
        var previewGrid = new Grid { ClipToBounds = true };

        // Deep studio base gradient
        var baseGrad = new LinearGradientBrush(
            palette.BaseTop,
            palette.BaseBot,
            new Point(0, 0),
            new Point(1, 1));
        baseGrad.Freeze();
        previewGrid.Background = baseGrad;

        if (palette.ShowOrbs)
        {
            // Upper-left luminous orb
            var orb1Brush = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0xD8, palette.Orb1.R, palette.Orb1.G, palette.Orb1.B), 0.0),
                new(Color.FromArgb(0x48, palette.Orb1.R, palette.Orb1.G, palette.Orb1.B), 0.55),
                new(Color.FromArgb(0x00, palette.Orb1.R, palette.Orb1.G, palette.Orb1.B), 1.0)
            })
            {
                Center = new Point(0.22, 0.22),
                GradientOrigin = new Point(0.22, 0.22),
                RadiusX = 0.80,
                RadiusY = 0.85
            };
            orb1Brush.Freeze();
            previewGrid.Children.Add(new Rectangle { Fill = orb1Brush, IsHitTestVisible = false });

            // Lower-right counter-glow orb
            var orb2Brush = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0xB8, palette.Orb2.R, palette.Orb2.G, palette.Orb2.B), 0.0),
                new(Color.FromArgb(0x36, palette.Orb2.R, palette.Orb2.G, palette.Orb2.B), 0.55),
                new(Color.FromArgb(0x00, palette.Orb2.R, palette.Orb2.G, palette.Orb2.B), 1.0)
            })
            {
                Center = new Point(0.84, 0.86),
                GradientOrigin = new Point(0.84, 0.86),
                RadiusX = 0.72,
                RadiusY = 0.76
            };
            orb2Brush.Freeze();
            previewGrid.Children.Add(new Rectangle { Fill = orb2Brush, IsHitTestVisible = false });
        }
        else
        {
            // Frosted pure-glass diagonal sheen
            var glassSheen = new LinearGradientBrush(
                Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x04, 0xFF, 0xFF, 0xFF),
                new Point(0, 0),
                new Point(1, 1));
            glassSheen.Freeze();
            previewGrid.Children.Add(new Rectangle { Fill = glassSheen, IsHitTestVisible = false });
        }

        // Subtle glass top highlight
        var topSheen = new LinearGradientBrush(
            Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF),
            Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
            new Point(0, 0),
            new Point(0, 0.55));
        topSheen.Freeze();
        previewGrid.Children.Add(new Rectangle { Fill = topSheen, IsHitTestVisible = false });

        if (selected)
        {
            var checkBadge = new Border
            {
                Width = 15,
                Height = 15,
                CornerRadius = new CornerRadius(7.5),
                Background = new SolidColorBrush(accentCol),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 4, 0),
                Child = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M 3,7.5 L 6,10.5 L 11.5,4.5"),
                    Stroke = Brushes.White,
                    StrokeThickness = 1.7,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Stretch = Stretch.Uniform,
                    Width = 8.5,
                    Height = 8.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            previewGrid.Children.Add(checkBadge);
        }

        var cardBorder = new Border
        {
            Height = 44,
            CornerRadius = new CornerRadius(11),
            ClipToBounds = true,
            BorderThickness = new Thickness(selected ? 1.8 : 0.8),
            BorderBrush = selected
                ? new SolidColorBrush(Color.FromArgb(0xEE, accentCol.R, accentCol.G, accentCol.B))
                : new SolidColorBrush(Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF)),
            Child = previewGrid
        };

        var caption = new TextBlock
        {
            Text = label,
            FontSize = 10.5,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 5, 0, 0),
            Foreground = (Brush)Application.Current.Resources[selected ? "PrimaryTextBrush" : "SecondaryTextBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var wrapper = new StackPanel
        {
            Margin = new Thickness(3, 0, 3, 0),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent
        };
        wrapper.Children.Add(cardBorder);
        wrapper.Children.Add(caption);
        wrapper.MouseLeftButtonUp += (_, _) => onClick();
        SpringInteraction.AttachPressScale(wrapper, 0.94);
        return wrapper;
    }

    private static Grid CreateAccentDot(Color fill, bool selected, string tooltip, bool isLast, Action onClick)
    {
        var container = new Grid
        {
            Width = 20,
            Height = 20,
            Margin = new Thickness(0, 0, isLast ? 0 : 8, 0),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            Background = Brushes.Transparent
        };

        // Smooth glossy macOS-style accent sphere (zero ugly outer double-ring!)
        Color hi = Color.FromRgb(
            (byte)Math.Min(255, fill.R + 36),
            (byte)Math.Min(255, fill.G + 36),
            (byte)Math.Min(255, fill.B + 36));
        Color lo = Color.FromRgb(
            (byte)Math.Max(0, fill.R - 18),
            (byte)Math.Max(0, fill.G - 18),
            (byte)Math.Max(0, fill.B - 18));

        var fillGrad = new LinearGradientBrush(hi, lo, new Point(0, 0), new Point(0, 1));
        fillGrad.Freeze();

        var orb = new Ellipse
        {
            Width = 20,
            Height = 20,
            Fill = fillGrad,
            Stroke = new SolidColorBrush(Color.FromArgb(selected ? (byte)0x55 : (byte)0x28, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 0.8
        };
        container.Children.Add(orb);

        if (selected)
        {
            container.Children.Add(new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            });
        }

        container.MouseLeftButtonUp += (_, _) => onClick();
        SpringInteraction.AttachPressScale(container, 0.88);
        return container;
    }

    private void OnReduceMotionToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.ReduceMotion = ToggleReduceMotion.IsChecked == true;
        SpringScheduler.ReduceMotionOverride = _manager.Settings.ReduceMotion;
        _manager.SaveSettings();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPopupToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.ShowConnectionPopup = TogglePopup.IsChecked == true;
        _manager.SaveSettings();
    }

    private void OnModelOverrideChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        AirPodsModel? model = (ComboModelOverride.SelectedItem as ComboBoxItem)?.Tag as AirPodsModel?;
        AirPodsColor? color = (ComboColorOverride.SelectedItem as ComboBoxItem)?.Tag as AirPodsColor?;
        _manager.ApplyDeviceVisualOverride(model, color);
    }

    private void OnColorOverrideChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        AirPodsModel? model = (ComboModelOverride.SelectedItem as ComboBoxItem)?.Tag as AirPodsModel?;
        AirPodsColor? color = (ComboColorOverride.SelectedItem as ComboBoxItem)?.Tag as AirPodsColor?;
        _manager.ApplyDeviceVisualOverride(model, color);
    }

    private void OnOpenCustomAssetsClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        string dir = _manager.AssetManager.EnsureCustomAssetsDirectory();
        OpenFolder(dir);
    }

    private void OnOpenCustomIconsClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        string dir = _manager.AssetManager.EnsureCustomIconsDirectory();
        OpenFolder(dir);
    }

    private void OnAutoPauseToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.AutoPauseOnEarRemove = ToggleAutoPause.IsChecked == true;
        _manager.SaveSettings();
    }

    private void OnAutoResumeToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.AutoResumeOnEarInsert = ToggleAutoResume.IsChecked == true;
        _manager.SaveSettings();
    }

    private void OnAllowOffToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _ = _manager.SetAllowOffModeAsync(ToggleAllowOff.IsChecked == true);
    }

    private void OnNotifyConnectToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.NotifyOnConnect = ToggleNotifyConnect.IsChecked == true;
        _manager.SaveSettings();
    }

    private void OnNotifyOtherDeviceToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.NotifyOnOtherDevice = ToggleNotifyOtherDevice.IsChecked == true;
        _manager.SaveSettings();
    }

    private void OnNotifyLowToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.NotifyOnLowBattery = ToggleNotifyLow.IsChecked == true;
        _manager.SaveSettings();
    }

    private void OnThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading || _manager is null) return;
        int val = (int)Math.Round(e.NewValue);
        _manager.Settings.LowBatteryThreshold = val;
        TxtThresholdVal.Text = $"{val}%";
        _manager.SaveSettings();
    }

    private void OnToggleDevDiagnostics(object sender, MouseButtonEventArgs e)
    {
        bool open = DevDiagnosticsPanel.Visibility != Visibility.Visible;
        DevDiagnosticsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        TxtDevChevron.Text = open ? "⌄" : "›";
        if (open && _manager is not null)
        {
            RefreshAboutSection(_manager.CurrentState);
        }
    }

    private async void OnDevRetryClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        BtnDevRetry.IsEnabled = false;
        try
        {
            _manager.RetryServiceTakeover();
            await _manager.ReconnectAapChannelAsync();
            RefreshAboutSection(_manager.CurrentState);
            TxtDevFeedback.Text = Loc.Current.DevRetrySent;
            TxtDevFeedback.Visibility = Visibility.Visible;
        }
        finally
        {
            BtnDevRetry.IsEnabled = true;
        }
    }

    private void OnDevLogsClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        var diag = _manager.GetServiceDiagnostics();
        string? logDir = System.IO.Path.GetDirectoryName(diag.ServiceLogPath);
        if (File.Exists(diag.ServiceLogPath))
        {
            try { Process.Start(new ProcessStartInfo(diag.ServiceLogPath) { UseShellExecute = true }); } catch { }
        }
        else if (!string.IsNullOrEmpty(logDir) && Directory.Exists(logDir))
        {
            OpenFolder(logDir);
        }
    }

    private void OnDevRecoverClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        if (!_manager.LaunchBluetoothRecovery())
        {
            TxtDevFeedback.Text = Loc.Current.DevRecoveryNotFound;
            TxtDevFeedback.Visibility = Visibility.Visible;
        }
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }
}

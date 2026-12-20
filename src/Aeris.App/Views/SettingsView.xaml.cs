using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.Core.Models;
using Aeris.Windows.Services;

namespace Aeris.App.Views;

public partial class SettingsView : UserControl
{
    private static readonly (string Hex, string PreviewHex, string TooltipRu, string TooltipEn)[] BackgroundPresets =
    [
        ("", "#1C1E26", "Стандартный", "Default"),
        ("#0E1B33", "#0E1B33", "Полночь", "Midnight Blue"),
        ("#090A0E", "#090A0E", "Обсидиан", "Obsidian"),
        ("#0D2620", "#0D2620", "Изумруд", "Emerald"),
        ("#1E1230", "#1E1230", "Аметист", "Amethyst"),
        ("#2A131C", "#2A131C", "Бордо", "Burgundy"),
        ("#241C14", "#241C14", "Бронза", "Warm Bronze")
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
            LblBgColor.Text = loc.BackgroundColorLabel;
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
            ToggleReduceMotion.IsChecked = s.ReduceMotion;
            TogglePopup.IsChecked = s.ShowConnectionPopup;
            ToggleAutoPause.IsChecked = s.AutoPauseOnEarRemove;
            ToggleAutoResume.IsChecked = s.AutoResumeOnEarInsert;
            ToggleAllowOff.IsChecked = s.AllowOffModeInBar;
            ToggleNotifyConnect.IsChecked = s.NotifyOnConnect;
            ToggleNotifyLow.IsChecked = s.NotifyOnLowBattery;
            SliderThreshold.Value = s.LowBatteryThreshold;
            TxtThresholdVal.Text = $"{s.LowBatteryThreshold}%";

            ComboLanguage.SelectedIndex = s.Language == "en" ? 1 : 0;

            ComboTheme.Items.Clear();
            ComboTheme.Items.Add(new ComboBoxItem { Tag = AppThemePreference.System, Content = loc.ThemeSystem });
            ComboTheme.Items.Add(new ComboBoxItem { Tag = AppThemePreference.Light, Content = loc.ThemeLight });
            ComboTheme.Items.Add(new ComboBoxItem { Tag = AppThemePreference.Dark, Content = loc.ThemeDark });
            ComboTheme.SelectedIndex = (int)s.Theme;

            TxtBgHex.Text = string.IsNullOrWhiteSpace(s.BackgroundTintHex) ? "" : s.BackgroundTintHex;
            BuildColorSwatches(s, loc);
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

    private void OnBgHexChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        string raw = TxtBgHex.Text.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            _manager.Settings.BackgroundTintHex = string.Empty;
            _manager.SaveSettings();
            BuildColorSwatches(_manager.Settings, Loc.Current);
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (DesignSystem.ThemeService.TryParseHexColor(raw, out _))
        {
            string norm = raw.StartsWith('#') ? raw.ToUpperInvariant() : "#" + raw.ToUpperInvariant();
            _manager.Settings.BackgroundTintHex = norm;
            _manager.SaveSettings();
            BuildColorSwatches(_manager.Settings, Loc.Current);
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void BuildColorSwatches(AppSettings s, Loc loc)
    {
        BgSwatchesPanel.Children.Clear();
        foreach (var p in BackgroundPresets)
        {
            bool selected = string.Equals(s.BackgroundTintHex ?? string.Empty, p.Hex, StringComparison.OrdinalIgnoreCase);
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(p.PreviewHex);
            var swatch = CreateSwatchButton(color, selected, loc.IsEn ? p.TooltipEn : p.TooltipRu, () =>
            {
                if (_manager is null) return;
                _isLoading = true;
                _manager.Settings.BackgroundTintHex = p.Hex;
                TxtBgHex.Text = p.Hex;
                _isLoading = false;
                _manager.SaveSettings();
                BuildColorSwatches(_manager.Settings, Loc.Current);
                AppearanceChanged?.Invoke(this, EventArgs.Empty);
            });
            BgSwatchesPanel.Children.Add(swatch);
        }

        AccentSwatchesPanel.Children.Clear();
        string curAccent = string.IsNullOrWhiteSpace(s.AccentColorHex) ? "#0A84FF" : s.AccentColorHex;
        foreach (var p in AccentPresets)
        {
            bool selected = string.Equals(curAccent, p.Hex, StringComparison.OrdinalIgnoreCase);
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(p.Hex);
            var swatch = CreateSwatchButton(color, selected, loc.IsEn ? p.TooltipEn : p.TooltipRu, () =>
            {
                if (_manager is null) return;
                _manager.Settings.AccentColorHex = p.Hex;
                _manager.SaveSettings();
                BuildColorSwatches(_manager.Settings, Loc.Current);
                AppearanceChanged?.Invoke(this, EventArgs.Empty);
            });
            AccentSwatchesPanel.Children.Add(swatch);
        }
    }

    private static Border CreateSwatchButton(System.Windows.Media.Color fill, bool selected, string tooltip, Action onClick)
    {
        var outer = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(2.5),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            BorderThickness = new Thickness(selected ? 1.8 : 0.8),
            BorderBrush = selected
                ? System.Windows.Media.Brushes.White
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF)),
            Background = System.Windows.Media.Brushes.Transparent
        };

        outer.Child = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = new System.Windows.Media.SolidColorBrush(fill)
        };

        outer.MouseLeftButtonUp += (_, _) => onClick();
        return outer;
    }

    private void OnReduceMotionToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.ReduceMotion = ToggleReduceMotion.IsChecked == true;
        SpringScheduler.ReduceMotionOverride = _manager.Settings.ReduceMotion;
        _manager.SaveSettings();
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
        string? logDir = Path.GetDirectoryName(diag.ServiceLogPath);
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

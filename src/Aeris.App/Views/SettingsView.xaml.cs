using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aeris.App.DesignSystem;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.Core.Models;
using Aeris.Windows.Services;

namespace Aeris.App.Views;

public partial class SettingsView : UserControl
{
    private const string CurrentAppVersion = "3.0.3";
    private const string GitHubRepoUrl = "https://github.com/Fuilex/Aeris";
    private const string GitHubDevUrl = "https://github.com/Fuilex";
    private const string GitHubReleasesApi = "https://api.github.com/repos/Fuilex/Aeris/releases?per_page=10";

    private static readonly HttpClient UpdateHttp = new() { Timeout = TimeSpan.FromSeconds(6) };

    private AirPodsManager? _manager;
    private readonly DispatcherTimer _aapSliderDebounce;
    private readonly SpringValue _devChevronAngle = new(0.0, 0.84, 0.24);
    private readonly SpringValue _devPanelOpacity = new(0.0, 1.0, 0.22);
    private readonly SpringValue _devPanelY = new(-6.0, 0.88, 0.24);
    private readonly SpringValue _scenariosChevronAngle = new(0.0, 0.84, 0.24);
    private readonly SpringValue _scenariosPanelOpacity = new(0.0, 1.0, 0.22);
    private readonly SpringValue _scenariosPanelY = new(-6.0, 0.88, 0.24);
    private readonly SpringValue _audioChevronAngle = new(0.0, 0.84, 0.24);
    private readonly SpringValue _audioPanelOpacity = new(0.0, 1.0, 0.22);
    private readonly SpringValue _audioPanelY = new(-6.0, 0.88, 0.24);
    private int? _pendingAdaptiveLevel;
    private int? _pendingToneVolume;
    private bool _isRecordingHotkey;
    private HotkeyActionKind _selectedHotkeyAction = HotkeyActionKind.CycleListeningMode;
    private bool _isDevOpen;
    private bool _isScenariosOpen;
    private bool _isAudioPipelineOpen;
    private bool _isPairingGuideOpen;
    private bool _isLoading;
    private string? _latestReleaseUrl;

    private static readonly HotkeyActionKind[] ConfigurableHotkeyActions =
    [
        HotkeyActionKind.CycleListeningMode,
        HotkeyActionKind.PreviousListeningMode,
        HotkeyActionKind.ModeOff,
        HotkeyActionKind.ModeTransparency,
        HotkeyActionKind.ModeAdaptive,
        HotkeyActionKind.ModeNoiseCancellation,
        HotkeyActionKind.HoldTransparency,
        HotkeyActionKind.ToggleConversationAwareness,
        HotkeyActionKind.ToggleMute,
        HotkeyActionKind.ToggleConnect,
        HotkeyActionKind.ConnectLast,
        HotkeyActionKind.DisconnectActive,
        HotkeyActionKind.ToggleWindow
    ];

    public event EventHandler? BackRequested;
    public event EventHandler? LanguageChanged;
    public event EventHandler? AppearanceChanged;
    public event EventHandler? StyleRequested;
    public event EventHandler? EqualizerRequested;
    public event EventHandler? ReplayWelcomeRequested;
    public event Func<bool>? HotkeysChanged;

    public SettingsView()
    {
        InitializeComponent();
        SpringInteraction.AttachPressScale(BackButton, 0.96);

        _devChevronAngle.Updated = (a, _) => DevChevronRotate.Angle = a;
        _devPanelOpacity.Updated = (o, _) =>
        {
            double c = Math.Clamp(o, 0.0, 1.0);
            DevDiagnosticsPanel.Opacity = c;
            if (!_isDevOpen && c <= 0.02)
                DevDiagnosticsPanel.Visibility = Visibility.Collapsed;
        };
        _devPanelY.Updated = (y, _) => DevPanelY.Y = y;

        _scenariosChevronAngle.Updated = (a, _) => ScenariosChevronRotate.Angle = a;
        _scenariosPanelOpacity.Updated = (o, _) =>
        {
            double c = Math.Clamp(o, 0.0, 1.0);
            ScenariosPanel.Opacity = c;
            if (!_isScenariosOpen && c <= 0.02)
                ScenariosPanel.Visibility = Visibility.Collapsed;
        };
        _scenariosPanelY.Updated = (y, _) => ScenariosPanelY.Y = y;

        _audioChevronAngle.Updated = (a, _) => AudioChevronRotate.Angle = a;
        _audioPanelOpacity.Updated = (o, _) =>
        {
            double c = Math.Clamp(o, 0.0, 1.0);
            AudioPipelinePanel.Opacity = c;
            if (!_isAudioPipelineOpen && c <= 0.02)
                AudioPipelinePanel.Visibility = Visibility.Collapsed;
        };
        _audioPanelY.Updated = (y, _) => AudioPanelY.Y = y;

        _aapSliderDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _aapSliderDebounce.Tick += async (_, _) =>
        {
            _aapSliderDebounce.Stop();
            if (_manager is null) return;
            if (_pendingAdaptiveLevel is int a)
            {
                _pendingAdaptiveLevel = null;
                await _manager.SetAdaptiveNoiseStrengthAsync(a);
            }
            if (_pendingToneVolume is int v)
            {
                _pendingToneVolume = null;
                await _manager.SetChimeVolumeAsync(v);
            }
        };
    }

    public void Bind(AirPodsManager manager)
    {
        _manager = manager;
        string? iconPng = _manager.AssetManager.GetAppIconPngPath();
        if (!string.IsNullOrEmpty(iconPng) && File.Exists(iconPng))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(iconPng, UriKind.Absolute);
                bmp.DecodePixelWidth = 128;
                bmp.EndInit();
                bmp.Freeze();
                AboutAppIcon.Source = bmp;
            }
            catch { }
        }
        RefreshUI();
    }

    internal void PrepareDocsView(bool expandScenarios, bool expandAudio, double scrollOffset)
    {
        _isScenariosOpen = expandScenarios;
        ScenariosPanel.Visibility = expandScenarios ? Visibility.Visible : Visibility.Collapsed;
        ScenariosPanel.Opacity = expandScenarios ? 1.0 : 0.0;
        ScenariosPanelY.Y = 0.0;
        ScenariosChevronRotate.Angle = expandScenarios ? 180.0 : 0.0;

        _isAudioPipelineOpen = expandAudio;
        AudioPipelinePanel.Visibility = expandAudio ? Visibility.Visible : Visibility.Collapsed;
        AudioPipelinePanel.Opacity = expandAudio ? 1.0 : 0.0;
        AudioPanelY.Y = 0.0;
        AudioChevronRotate.Angle = expandAudio ? 180.0 : 0.0;

        UpdateLayout();
        SettingsScrollViewer.ScrollToVerticalOffset(scrollOffset);
        UpdateLayout();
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
            HdrHeadphones.Text = loc.SectionHeadphones;
            HdrNotifications.Text = loc.SectionNotifications;
            HdrAbout.Text = loc.SectionAbout;
            HdrDeveloper.Text = loc.SectionDeveloper;

            LblAutoStart.Text = loc.LaunchWithWindows;
            LblStartMinimized.Text = loc.StartMinimized;
            LblSmoothScroll.Text = loc.SmoothScrollingLabel;
            LblLanguage.Text = loc.LanguageLabel;
            LblFollowAccent.Text = loc.FollowWindowsAccentLabel;
            LblStyleRow.Text = loc.StyleTitle;
            ValStyleSummary.Text = loc.FormatBackgroundStyleName(s.BackgroundStyle);
            UpdateStylePreviewSwatch(s);

            LblAutoPause.Text = loc.AutoPauseLabel;
            LblAutoPauseMode.Text = loc.AutoPauseModeLabel;
            if (ComboAutoPauseMode.Items.Count >= 2)
            {
                ((ComboBoxItem)ComboAutoPauseMode.Items[0]).Content = loc.AutoPauseBothBuds;
                ((ComboBoxItem)ComboAutoPauseMode.Items[1]).Content = loc.AutoPauseOneBud;
            }
            LblAutoResume.Text = loc.AutoResumeLabel;
            LblConvWindowsDuck.Text = loc.ConvWindowsDuckLabel;
            LblConvActionMode.Text = loc.IsEn ? "Conversation Action" : "Действие при разговоре";
            if (ComboConvActionMode.Items.Count >= 5)
            {
                ((ComboBoxItem)ComboConvActionMode.Items[0]).Content = loc.IsEn ? "Duck All Media" : "Приглушить всё";
                ((ComboBoxItem)ComboConvActionMode.Items[1]).Content = loc.IsEn ? "Music Only" : "Только музыка";
                ((ComboBoxItem)ComboConvActionMode.Items[2]).Content = loc.IsEn ? "Selected Apps" : "Список программ";
                ((ComboBoxItem)ComboConvActionMode.Items[3]).Content = loc.IsEn ? "Pause Media" : "Пауза";
                ((ComboBoxItem)ComboConvActionMode.Items[4]).Content = loc.IsEn ? "Hardware Only" : "Только аппаратно";
            }
            HdrScenarios.Text = loc.IsEn ? "SCENARIOS & AUDIO" : "СЦЕНАРИИ И АУДИО";
            LblScenariosExpand.Text = loc.IsEn ? "Scenarios & App Volume" : "Сценарии и громкость программ";
            TxtScenariosSummary.Text = loc.IsEn ? $"{s.ScenarioProfiles.Count} profiles" : $"{s.ScenarioProfiles.Count} проф.";
            LblScenarioProfile.Text = loc.IsEn ? "Profile" : "Профиль";
            BtnApplyScenario.Content = loc.IsEn ? "Apply" : "Применить";
            LblQuickTransparency.Text = loc.IsEn ? "Timed Transparency" : "Временная прозрачность";
            BtnReleaseDevice.Content = loc.IsEn ? "Release" : "Отпустить";
            BtnUndoAutomation.Content = loc.IsEn ? "Undo Last" : "Отменить последнее";
            BtnPauseAutomations.Content = _manager.StateCoordinator.AreRulesPaused
                ? (loc.IsEn ? "Resume Rules" : "Возобновить")
                : (loc.IsEn ? "Pause Rules (1h)" : "Пауза правил (1 ч)");
            LblAppSessions.Text = loc.IsEn ? "Per-App Volume on AirPods" : "Громкость программ на AirPods";
            BtnRefreshSessions.Content = loc.IsEn ? "Refresh" : "Обновить";

            ComboScenarioProfile.Items.Clear();
            foreach (var prof in s.ScenarioProfiles)
                ComboScenarioProfile.Items.Add(new ComboBoxItem { Tag = prof.Id, Content = prof.Name });
            if (ComboScenarioProfile.Items.Count > 0)
                ComboScenarioProfile.SelectedIndex = 0;

            RefreshAutomationAuditAndSessions();
            RefreshAudioPipelineSection();
            RefreshHearingAndHeartRateSection();
            SelectComboByTag(ComboUpdateChannel, s.UpdateChannel.ToString());
            LblUpdateChannel.Text = loc.IsEn ? "Update Channel" : "Канал обновлений";
            if (ComboUpdateChannel.Items.Count >= 2)
            {
                ((ComboBoxItem)ComboUpdateChannel.Items[0]).Content = loc.IsEn ? "Stable" : "Стабильный";
                ((ComboBoxItem)ComboUpdateChannel.Items[1]).Content = loc.IsEn ? "Beta / Test" : "Бета / тест";
            }
            LblConvDuckLevel.Text = loc.ConvDuckLevelLabel;
            LblAllowOff.Text = loc.AllowOffModeTitle;
            LblOneBudAnc.Text = loc.OneBudAncLabel;
            LblMicrophone.Text = loc.MicrophoneLabel;
            if (ComboMicrophone.Items.Count >= 3)
            {
                ((ComboBoxItem)ComboMicrophone.Items[0]).Content = loc.MicAutomatic;
                ((ComboBoxItem)ComboMicrophone.Items[1]).Content = loc.MicAlwaysLeft;
                ((ComboBoxItem)ComboMicrophone.Items[2]).Content = loc.MicAlwaysRight;
            }
            LblAdaptiveStrength.Text = loc.AdaptiveStrengthLabel;
            LblToneVolume.Text = loc.ToneVolumeLabel;
            LblHoldDuration.Text = loc.HoldDurationLabel;
            if (ComboPressSpeed.Items.Count >= 3)
            {
                ((ComboBoxItem)ComboPressSpeed.Items[0]).Content = loc.PressSpeedDefault;
                ((ComboBoxItem)ComboPressSpeed.Items[1]).Content = loc.PressSpeedSlower;
                ((ComboBoxItem)ComboPressSpeed.Items[2]).Content = loc.PressSpeedSlowest;
            }
            if (ComboHoldDuration.Items.Count >= 3)
            {
                ((ComboBoxItem)ComboHoldDuration.Items[0]).Content = loc.HoldDurationDefault;
                ((ComboBoxItem)ComboHoldDuration.Items[1]).Content = loc.HoldDurationShorter;
                ((ComboBoxItem)ComboHoldDuration.Items[2]).Content = loc.HoldDurationShortest;
            }
            LblStemModes.Text = loc.StemModesLabel;
            ChkStemOff.Content = loc.ModeOff;
            ChkStemTransparency.Content = loc.ModeTransparency;
            ChkStemAdaptive.Content = loc.ModeAdaptive;
            ChkStemAnc.Content = loc.ModeNoiseCancellation;
            LblSettingsEqualizer.Text = loc.EqualizerTitle;
            LblHotkey.Text = loc.HotkeysLabel;
            LblHotkeySound.Text = loc.HotkeySoundLabel;

            ComboHotkeyAction.Items.Clear();
            int selIdx = 0;
            for (int i = 0; i < ConfigurableHotkeyActions.Length; i++)
            {
                var act = ConfigurableHotkeyActions[i];
                ComboHotkeyAction.Items.Add(new ComboBoxItem { Tag = act, Content = loc.FormatHotkeyAction(act) });
                if (act == _selectedHotkeyAction) selIdx = i;
            }
            ComboHotkeyAction.SelectedIndex = selIdx;

            if (!_isRecordingHotkey)
                UpdateHotkeyButtonVisual(s.Hotkeys.GetGesture(_selectedHotkeyAction));

            LblCasePopup.Text = loc.CasePopupLabel;
            LblPairSelect.Text = loc.PairSwitcherLabel;
            BtnPairDisconnect.Content = loc.PairDisconnect;
            BtnPairReconnect.Content = loc.PairReconnect;
            BtnPairForget.Content = loc.PairForgetLocal;
            LblPairingGuideHeader.Text = loc.PairingGuideTitle;

            HdrAudioFindMy.Text = loc.SectionAudioFindMy;
            LblFindMyTitle.Text = loc.FindMyTitle;
            UpdateFindMyButtons();
            BtnRenameSave.Content = loc.RenameSaveButton;

            LblPopup.Text = loc.ConnectionPopupLabel;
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
            LblDevConvDiag.Text = loc.DevConversationDiagLabel;
            BtnDevRetry.Content = loc.DevBtnRetry;
            BtnDevLogs.Content = loc.DevBtnLogs;
            BtnDevCopy.Content = loc.DevBtnCopy;
            TxtDevRecover.Text = loc.DevBtnRecover;

            HdrAboutApp.Text = loc.SectionAboutApp;
            LblAboutAppDev.Text = loc.AboutAppDeveloper;
            LblAboutAppLicense.Text = loc.AboutAppLicense;
            BtnCheckUpdates.Content = loc.AboutAppCheckUpdates;

            ToggleAutoStart.IsChecked = s.AutoStart;
            ToggleStartMinimized.IsChecked = s.StartMinimized;
            ToggleSmoothScroll.IsChecked = s.SmoothScrolling;
            SmoothSpringScrollBehavior.GlobalEnabled = s.SmoothScrolling;
            LblMacOsStyle.Text = loc.IsEn ? "macOS Window Style" : "Стиль окна macOS";
            SubMacOsStyle.Text = loc.IsEn ? "Liquid Glass rounded corners & traffic lights" : "Скругление Liquid Glass и кнопки светофора";
            ToggleMacOsStyle.IsChecked = s.MacOsWindowStyle;
            ToggleFollowAccent.IsChecked = s.FollowWindowsAccent;
            TogglePopup.IsChecked = s.ShowConnectionPopup;
            ToggleCasePopup.IsChecked = s.ShowCaseOpenPopup;
            ToggleHotkeySound.IsChecked = s.Hotkeys.PlayConfirmationSound;
            ToggleAutoPause.IsChecked = s.AutoPauseOnEarRemove;
            var pair = _manager.GetActivePairSettings();
            ComboAutoPauseMode.SelectedIndex = pair.EarPauseMode == EarPauseMode.OnOneBudRemoved ? 1 : 0;
            ToggleAutoResume.IsChecked = s.AutoResumeOnEarInsert;
            ToggleConvWindowsDuck.IsChecked = pair.ConversationWindowsDuckingEnabled;
            SliderConvDuckLevel.Value = Math.Clamp(pair.ConversationDuckLevelPercent, 10, 90);
            TxtConvDuckLevelVal.Text = $"{Math.Clamp(pair.ConversationDuckLevelPercent, 10, 90)}%";
            ToggleAllowOff.IsChecked = s.AllowOffModeInBar;
            ToggleNotifyConnect.IsChecked = s.NotifyOnConnect;
            ToggleNotifyOtherDevice.IsChecked = s.NotifyOnOtherDevice;
            ToggleNotifyLow.IsChecked = s.NotifyOnLowBattery;
            SliderThreshold.Value = s.LowBatteryThreshold;
            TxtThresholdVal.Text = $"{s.LowBatteryThreshold}%";

            ComboLanguage.SelectedIndex = s.Language == "en" ? 1 : 0;

            RefreshAboutSection(_manager.CurrentState);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void UpdateStylePreviewSwatch(AppSettings s)
    {
        bool isDark = ThemeService.ResolveIsDark(s.Theme);
        var palette = ThemeService.GetAuraPalette(s.BackgroundStyle, s.AccentColorHex, isDark);
        var grad = palette.ShowOrbs
            ? new LinearGradientBrush(palette.Orb1, palette.Orb2, new Point(0, 0), new Point(1, 1))
            : new LinearGradientBrush(Color.FromRgb(0x3A, 0x3C, 0x46), Color.FromRgb(0x18, 0x1A, 0x22), new Point(0, 0), new Point(1, 1));
        grad.Freeze();
        StylePreviewDot.Background = grad;
    }

    public void RefreshAboutSection(AirPodsDeviceState state)
    {
        var loc = Loc.Current;
        var caps = Aeris.Core.Services.DeviceCapabilitiesService.GetCapabilities(state.ResolvedModel);
        bool canAap = state.IsAdvancedControlAvailable;

        RowSettingsEqualizer.Visibility = caps.SupportsCustomEq ? Visibility.Visible : Visibility.Collapsed;
        DivSettingsEqualizer.Visibility = caps.SupportsCustomEq ? Visibility.Visible : Visibility.Collapsed;
        ValSettingsEqualizer.Text = state.CustomEq.IsCustom ? loc.EqualizerCustom : loc.EqualizerRecommended;

        RowAutoPauseMode.Visibility = !caps.IsOverEarSingleBattery ? Visibility.Visible : Visibility.Collapsed;
        DivAutoPauseMode.Visibility = RowAutoPauseMode.Visibility;
        RowConvWindowsDuck.Visibility = caps.SupportsConversationAwareness ? Visibility.Visible : Visibility.Collapsed;
        DivConvWindowsDuck.Visibility = RowConvWindowsDuck.Visibility;
        RowConvDuckLevel.Visibility = caps.SupportsConversationAwareness ? Visibility.Visible : Visibility.Collapsed;
        DivConvDuckLevel.Visibility = RowConvDuckLevel.Visibility;

        RowOneBudAnc.Visibility = caps.SupportsNoiseCancellation && !caps.IsOverEarSingleBattery ? Visibility.Visible : Visibility.Collapsed;
        DivOneBudAnc.Visibility = RowOneBudAnc.Visibility;
        RowAdaptiveStrength.Visibility = caps.SupportsAdaptive ? Visibility.Visible : Visibility.Collapsed;
        DivAdaptiveStrength.Visibility = RowAdaptiveStrength.Visibility;
        RowMicrophone.Visibility = caps.SupportsMicrophoneSelection ? Visibility.Visible : Visibility.Collapsed;
        RowPressSpeed.Visibility = caps.SupportsPressSpeed ? Visibility.Visible : Visibility.Collapsed;
        DivPressSpeed.Visibility = RowPressSpeed.Visibility;
        LblPressSpeed.Text = caps.UsesHeadControlButton ? loc.PressSpeedMaxLabel : loc.PressSpeedLabel;
        RowHoldDuration.Visibility = caps.SupportsHoldDuration ? Visibility.Visible : Visibility.Collapsed;
        DivHoldDuration.Visibility = RowHoldDuration.Visibility;
        RowStemModes.Visibility = caps.SupportsStemModes ? Visibility.Visible : Visibility.Collapsed;
        DivStemModes.Visibility = RowStemModes.Visibility;

        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            ToggleOneBudAnc.IsChecked = state.EffectiveOneBudAnc == true;
            ToggleOneBudAnc.IsEnabled = canAap;

            var effMic = state.EffectiveMicrophoneMode ?? MicrophoneMode.Automatic;
            ComboMicrophone.SelectedIndex = effMic switch
            {
                MicrophoneMode.AlwaysLeft => 1,
                MicrophoneMode.AlwaysRight => 2,
                _ => 0
            };
            ComboMicrophone.IsEnabled = canAap;

            int effAdaptive = state.EffectiveAdaptiveNoiseStrength ?? 50;
            SliderAdaptiveStrength.Value = effAdaptive;
            SliderAdaptiveStrength.IsEnabled = canAap;
            TxtAdaptiveStrengthVal.Text = state.EffectiveAdaptiveNoiseStrength.HasValue ? $"{effAdaptive}%" : "—";

            int effChime = Math.Clamp(state.EffectiveChimeVolume ?? 100, 15, 100);
            SliderToneVolume.Value = effChime;
            SliderToneVolume.IsEnabled = canAap;
            TxtToneVolumeVal.Text = state.EffectiveChimeVolume.HasValue ? $"{effChime}%" : "—";

            ComboPressSpeed.SelectedIndex = (int)(state.EffectivePressSpeed ?? PressSpeed.Default);
            ComboPressSpeed.IsEnabled = canAap;
            ComboHoldDuration.SelectedIndex = (int)(state.EffectiveHoldDuration ?? HoldDuration.Default);
            ComboHoldDuration.IsEnabled = canAap;

            bool allowOffNow = (_manager?.Settings.AllowOffModeInBar ?? true) && (state.EffectiveAllowOff ?? true);
            var supportedStem = Aeris.Core.Services.StemModesPolicy.GetSupportedMask(caps, allowOffNow);
            var activeStem = state.EffectiveStemModes ?? (StemModes.NoiseCancellation | StemModes.Transparency);
            ChkStemOff.Visibility = (supportedStem & StemModes.Off) != 0 ? Visibility.Visible : Visibility.Collapsed;
            ChkStemTransparency.Visibility = (supportedStem & StemModes.Transparency) != 0 ? Visibility.Visible : Visibility.Collapsed;
            ChkStemAdaptive.Visibility = (supportedStem & StemModes.Adaptive) != 0 ? Visibility.Visible : Visibility.Collapsed;
            ChkStemAnc.Visibility = (supportedStem & StemModes.NoiseCancellation) != 0 ? Visibility.Visible : Visibility.Collapsed;
            ChkStemOff.IsChecked = (activeStem & StemModes.Off) != 0;
            ChkStemTransparency.IsChecked = (activeStem & StemModes.Transparency) != 0;
            ChkStemAdaptive.IsChecked = (activeStem & StemModes.Adaptive) != 0;
            ChkStemAnc.IsChecked = (activeStem & StemModes.NoiseCancellation) != 0;
            ChkStemOff.IsEnabled = canAap;
            ChkStemTransparency.IsEnabled = canAap;
            ChkStemAdaptive.IsEnabled = canAap;
            ChkStemAnc.IsEnabled = canAap;

            // Multi-pair selector & model-specific pairing guide (W01 / W02)
            if (state.KnownPairs.Count > 1)
            {
                RowPairSelect.Visibility = Visibility.Visible;
                ComboActivePair.Items.Clear();
                int activeIdx = 0;
                for (int i = 0; i < state.KnownPairs.Count; i++)
                {
                    var p = state.KnownPairs[i];
                    string badge = p.IsConnected ? "● " : "○ ";
                    ComboActivePair.Items.Add(new ComboBoxItem { Tag = p.BluetoothAddress, Content = $"{badge}{p.DisplayName}" });
                    if (p.IsSelected) activeIdx = i;
                }
                ComboActivePair.SelectedIndex = activeIdx;
            }
            else
            {
                RowPairSelect.Visibility = Visibility.Collapsed;
            }
            BtnPairDisconnect.IsEnabled = state.IsConnected;
            BtnPairReconnect.IsEnabled = state.IsPaired;
            BtnPairForget.IsEnabled = !string.IsNullOrWhiteSpace(state.BluetoothAddress);

            var guide = PairingGuideCatalog.GetGuide(state.ResolvedModel, loc.IsEn);
            TxtPairingGuideSteps.Text = string.Join("\n", guide.Steps.Select((step, idx) => $"{idx + 1}. {step}")) + "\n" + guide.SwitchNotice;

            if (_manager is not null)
            {
                var pair = _manager.GetActivePairSettings();
                ComboAutoPauseMode.SelectedIndex = pair.EarPauseMode == EarPauseMode.OnOneBudRemoved ? 1 : 0;
                ToggleConvWindowsDuck.IsChecked = pair.ConversationWindowsDuckingEnabled;
                ComboConvActionMode.SelectedIndex = Math.Clamp((int)pair.ConversationActionMode, 0, 4);
                int duckPct = Math.Clamp(pair.ConversationDuckLevelPercent, 10, 90);
                SliderConvDuckLevel.Value = duckPct;
                TxtConvDuckLevelVal.Text = $"{duckPct}%";
                RowConvActionMode.Visibility = RowConvWindowsDuck.Visibility;
                DivConvActionMode.Visibility = RowConvWindowsDuck.Visibility;
            }

            BtnFindLeft.IsEnabled = state.IsConnected;
            BtnFindRight.IsEnabled = state.IsConnected;
            BtnFindBoth.IsEnabled = state.IsConnected;

            if (!TxtRenameInput.IsFocused)
                TxtRenameInput.Text = state.FriendlyName;
            TxtRenameInput.IsEnabled = canAap;
            BtnRenameSave.IsEnabled = canAap;
        }
        finally
        {
            _isLoading = prevLoading;
        }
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
            var green = (Brush)Application.Current.Resources["BatteryGreenBrush"];
            var amber = (Brush)Application.Current.Resources["BatteryAmberBrush"];
            var red = (Brush)Application.Current.Resources["BatteryRedBrush"];
            var accent = (Brush)Application.Current.Resources["AccentBrush"];

            bool svcOk = diag.ServiceStatus == AerisServiceStatus.Running;
            bool svcWarn = diag.ServiceStatus is AerisServiceStatus.Starting or AerisServiceStatus.NativeGuard or AerisServiceStatus.RestartRequired;
            DotDevService.Fill = svcOk ? green : svcWarn ? amber : red;
            DotDevUsbIp.Fill = diag.IsUsbIpInstalled ? green : red;
            DotDevAap.Fill = diag.IsAapChannelConnected ? green : svcOk ? accent : red;

            DevSummaryDot.Fill = diag.IsAapChannelConnected ? green : svcOk ? accent : svcWarn ? amber : red;
            TxtDevSummary.Text = diag.IsAapChannelConnected
                ? loc.DevStatusConnected
                : loc.FormatServiceStatus(diag.ServiceStatus);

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

            var cd = state.ConversationDiagnostics;
            string lvlPart = cd.Level0x4BCount > 0 ? $"0x4B×{cd.Level0x4BCount} (L={cd.Last0x4BLevel})" : "0x4B: 0";
            string epPart = cd.IsEndpointBound ? "Out: OK" : "Out: none";
            string stPart = cd.EpisodeState.ToString();
            ValDevConvDiag.Text = $"{lvlPart} • {stPart} • {epPart}";
            ValDevConvDiag.ToolTip =
                $"0x28 sync: {state.ConversationAwarenessSync.Status} (confirmed={cd.Last0x28ReportedValue?.ToString() ?? "n/a"}, writeOk={cd.Last0x28WriteSucceeded?.ToString() ?? "n/a"})\n" +
                $"0x4B count={cd.Level0x4BCount}, lastLevel={cd.Last0x4BLevel?.ToString() ?? "n/a"}\n" +
                $"Endpoint={cd.BoundEndpointName ?? "none"}\n" +
                $"State={cd.EpisodeState}, PreDuck={cd.PreDuckVolume?.ToString("P0") ?? "n/a"}, LastApplied={cd.LastAppliedVolume?.ToString("P0") ?? "n/a"}\n" +
                $"LastSkip={cd.LastSkipReason ?? "none"}, LastResult={cd.LastVolumeApplyResult ?? "none"}";
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void OnOpenStyleClick(object sender, MouseButtonEventArgs e) => StyleRequested?.Invoke(this, EventArgs.Empty);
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

    private void OnSmoothScrollToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        bool enabled = ToggleSmoothScroll.IsChecked == true;
        _manager.Settings.SmoothScrolling = enabled;
        SmoothSpringScrollBehavior.GlobalEnabled = enabled;
        _manager.SaveSettings();
    }

    private void OnMacOsStyleToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.MacOsWindowStyle = ToggleMacOsStyle.IsChecked == true;
        _manager.SaveSettings();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnFollowAccentToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.FollowWindowsAccent = ToggleFollowAccent.IsChecked == true;
        _manager.SaveSettings();
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnCasePopupToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.ShowCaseOpenPopup = ToggleCasePopup.IsChecked == true;
        _manager.SaveSettings();
    }

    private void OnHotkeySoundToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.Hotkeys.PlayConfirmationSound = ToggleHotkeySound.IsChecked == true;
        _manager.SaveSettings();
    }

    private void OnPressSpeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboPressSpeed.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int val))
            _ = _manager.SetPressSpeedAsync((PressSpeed)Math.Clamp(val, 0, 2));
    }

    private void OnHoldDurationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboHoldDuration.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int val))
            _ = _manager.SetHoldDurationAsync((HoldDuration)Math.Clamp(val, 0, 2));
    }

    private async void OnStemModeCheckClick(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        StemModes desired = StemModes.None;
        if (ChkStemOff.IsChecked == true) desired |= StemModes.Off;
        if (ChkStemTransparency.IsChecked == true) desired |= StemModes.Transparency;
        if (ChkStemAdaptive.IsChecked == true) desired |= StemModes.Adaptive;
        if (ChkStemAnc.IsChecked == true) desired |= StemModes.NoiseCancellation;

        var caps = Aeris.Core.Services.DeviceCapabilitiesService.GetCapabilities(_manager.CurrentState.ResolvedModel);
        bool allowOff = _manager.Settings.AllowOffModeInBar && (_manager.CurrentState.EffectiveAllowOff ?? true);
        if (!Aeris.Core.Services.StemModesPolicy.TryValidate(desired, caps, allowOff, out var sanitized, out _))
        {
            TxtStemModesHint.Text = Loc.Current.StemModesHint;
            TxtStemModesHint.Visibility = Visibility.Visible;
            RefreshAboutSection(_manager.CurrentState);
            return;
        }
        TxtStemModesHint.Visibility = Visibility.Collapsed;
        await _manager.SetStemModesAsync(sanitized);
    }

    private void OnHotkeyActionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboHotkeyAction.SelectedItem is ComboBoxItem item && item.Tag is HotkeyActionKind action)
        {
            _selectedHotkeyAction = action;
            _isRecordingHotkey = false;
            TxtHotkeyHint.Visibility = Visibility.Collapsed;
            UpdateHotkeyButtonVisual(_manager.Settings.Hotkeys.GetGesture(action));
        }
    }

    private void OnActivePairChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboActivePair.SelectedItem is ComboBoxItem item && item.Tag is string addr && !string.IsNullOrWhiteSpace(addr))
        {
            _ = _manager.SelectPairAsync(addr);
        }
    }

    private void OnPairDisconnectClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null || string.IsNullOrWhiteSpace(_manager.CurrentState.BluetoothAddress)) return;
        _ = _manager.DisconnectPairAsync(_manager.CurrentState.BluetoothAddress);
    }

    private void OnPairReconnectClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null || string.IsNullOrWhiteSpace(_manager.CurrentState.BluetoothAddress)) return;
        _ = _manager.ReconnectPairAsync(_manager.CurrentState.BluetoothAddress);
    }

    private void OnPairForgetClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null || string.IsNullOrWhiteSpace(_manager.CurrentState.BluetoothAddress)) return;
        _manager.ForgetLocalPairProfile(_manager.CurrentState.BluetoothAddress);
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

    private void OnPopupToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.ShowConnectionPopup = TogglePopup.IsChecked == true;
        _manager.SaveSettings();
    }

    private void OnAutoPauseToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.AutoPauseOnEarRemove = ToggleAutoPause.IsChecked == true;
        _manager.SaveSettings();
    }

    private void OnAutoPauseModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboAutoPauseMode.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int val))
        {
            _manager.SetEarPauseMode((EarPauseMode)Math.Clamp(val, 0, 1));
        }
    }

    private void OnAutoResumeToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.AutoResumeOnEarInsert = ToggleAutoResume.IsChecked == true;
        _manager.SaveSettings();
    }

    private void OnConvWindowsDuckToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.SetConversationWindowsDucking(ToggleConvWindowsDuck.IsChecked == true);
    }

    private void OnConvActionModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboConvActionMode.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int val))
            _manager.SetConversationActionMode((ConversationActionMode)Math.Clamp(val, 0, 4));
    }

    private async void OnApplyScenarioClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null || ComboScenarioProfile.SelectedItem is not ComboBoxItem item || item.Tag is not string id)
            return;
        var profile = _manager.Settings.ScenarioProfiles.FirstOrDefault(p => p.Id == id);
        if (profile is not null)
        {
            await _manager.ApplyScenarioProfileAsync(profile);
            RefreshAutomationAuditAndSessions();
        }
    }

    private void OnTimedTransparency15Click(object sender, RoutedEventArgs e) => _ = _manager?.TriggerTimedTransparencyAsync(15);
    private void OnTimedTransparency30Click(object sender, RoutedEventArgs e) => _ = _manager?.TriggerTimedTransparencyAsync(30);
    private void OnTimedTransparency60Click(object sender, RoutedEventArgs e) => _ = _manager?.TriggerTimedTransparencyAsync(60);

    private async void OnReleaseAirPodsClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        string msg = await _manager.ReleaseAirPodsToOtherDeviceAsync();
        TxtLastAutomationReason.Text = msg;
    }

    private async void OnUndoAutomationClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        await _manager.UndoLastAutomatedChangeAsync();
        RefreshAutomationAuditAndSessions();
    }

    private void OnPauseAutomationsClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        if (_manager.StateCoordinator.AreRulesPaused)
            _manager.StateCoordinator.ResumeAutomations();
        else
            _manager.StateCoordinator.PauseAutomations(TimeSpan.FromHours(1));
        RefreshUI();
    }

    private void OnRefreshAppSessionsClick(object sender, RoutedEventArgs e) => RefreshAutomationAuditAndSessions();

    private void RefreshAutomationAuditAndSessions()
    {
        if (_manager is null) return;
        bool en = Loc.Current.IsEn;
        var latest = _manager.StateCoordinator.GetLatestChange();
        if (latest is not null)
        {
            string undoneTag = latest.Undone ? (en ? " (undone)" : " (отменено)") : string.Empty;
            TxtLastAutomationReason.Text = $"{latest.SourceName}: {latest.Parameter} {latest.PreviousValue} → {latest.NewValue}{undoneTag}";
        }
        else
        {
            TxtLastAutomationReason.Text = en
                ? "No automated changes yet"
                : "Автоматических изменений пока не было";
        }
        BtnUndoAutomation.IsEnabled = latest is { Undone: false };

        AppSessionsListPanel.Children.Clear();
        var sessions = _manager.SessionController.GetActiveSessions();
        if (sessions.Count == 0)
        {
            AppSessionsListPanel.Children.Add(new TextBlock
            {
                Text = en ? "No active audio apps on AirPods" : "Нет активных аудиопрограмм на AirPods",
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["SecondaryTextBrush"],
                Margin = new Thickness(0, 2, 0, 4)
            });
            return;
        }

        foreach (var sess in sessions.Take(8))
        {
            var row = new Grid { Height = 34 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameTxt = new TextBlock
            {
                Text = sess.DisplayName,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)Application.Current.Resources["PrimaryTextBrush"]
            };
            Grid.SetColumn(nameTxt, 0);
            row.Children.Add(nameTxt);

            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(right, 1);
            var valText = new TextBlock
            {
                Text = $"{(int)Math.Round(sess.Volume01 * 100)}%",
                Width = 34,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["SecondaryTextBrush"]
            };
            var slider = new Slider
            {
                Width = 104,
                Minimum = 0,
                Maximum = 100,
                Value = Math.Round(sess.Volume01 * 100),
                VerticalAlignment = VerticalAlignment.Center
            };
            string appId = sess.AppId;
            slider.ValueChanged += (_, args) =>
            {
                int pct = (int)Math.Round(args.NewValue);
                valText.Text = $"{pct}%";
                _manager.SessionController.SetAppVolume(appId, pct / 100f);
            };
            right.Children.Add(slider);
            right.Children.Add(valText);
            row.Children.Add(right);
            AppSessionsListPanel.Children.Add(row);
        }
    }

    private void OnConvDuckLevelChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading || _manager is null) return;
        int val = (int)Math.Round(e.NewValue);
        TxtConvDuckLevelVal.Text = $"{val}%";
        _manager.SetConversationDuckLevelPercent(val);
    }

    private void OnAllowOffToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _ = _manager.SetAllowOffModeAsync(ToggleAllowOff.IsChecked == true);
    }

    private void OnOneBudAncToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _ = _manager.SetOneBudAncAsync(ToggleOneBudAnc.IsChecked == true);
    }

    private void OnMicrophoneChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboMicrophone.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int val))
        {
            _ = _manager.SetMicrophoneModeAsync((MicrophoneMode)Math.Clamp(val, 0, 2));
        }
    }

    private void OnAdaptiveStrengthChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading || _manager is null) return;
        int val = (int)Math.Round(e.NewValue);
        TxtAdaptiveStrengthVal.Text = $"{val}%";
        _pendingAdaptiveLevel = val;
        _aapSliderDebounce.Stop();
        _aapSliderDebounce.Start();
    }

    private void OnToneVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading || _manager is null) return;
        int val = (int)Math.Round(e.NewValue);
        TxtToneVolumeVal.Text = $"{val}%";
        _pendingToneVolume = val;
        _aapSliderDebounce.Stop();
        _aapSliderDebounce.Start();
    }

    private void UpdateHotkeyButtonVisual(string? gesture)
    {
        var loc = Loc.Current;
        if (_isRecordingHotkey)
        {
            BtnHotkeyRecord.Content = loc.HotkeyPressKeys;
            BtnHotkeyRecord.Background = (Brush)Application.Current.Resources["AccentBrush"];
            BtnHotkeyRecord.Foreground = Brushes.White;
            TxtHotkeyHint.Text = loc.HotkeyHint;
            TxtHotkeyHint.Foreground = (Brush)Application.Current.Resources["SecondaryTextBrush"];
            TxtHotkeyHint.Visibility = Visibility.Visible;
        }
        else
        {
            BtnHotkeyRecord.Content = string.IsNullOrWhiteSpace(gesture) ? loc.HotkeyDisabled : gesture;
            BtnHotkeyRecord.ClearValue(BackgroundProperty);
            BtnHotkeyRecord.ClearValue(ForegroundProperty);
        }
    }

    private void OnHotkeyRecordClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        _isRecordingHotkey = !_isRecordingHotkey;
        if (_isRecordingHotkey)
        {
            UpdateHotkeyButtonVisual(_manager.Settings.Hotkeys.GetGesture(_selectedHotkeyAction));
            BtnHotkeyRecord.Focus();
            Keyboard.Focus(BtnHotkeyRecord);
        }
        else
        {
            TxtHotkeyHint.Visibility = Visibility.Collapsed;
            UpdateHotkeyButtonVisual(_manager.Settings.Hotkeys.GetGesture(_selectedHotkeyAction));
        }
    }

    private void OnHotkeyLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_isRecordingHotkey || _manager is null) return;
        _isRecordingHotkey = false;
        TxtHotkeyHint.Visibility = Visibility.Collapsed;
        UpdateHotkeyButtonVisual(_manager.Settings.Hotkeys.GetGesture(_selectedHotkeyAction));
    }

    private void OnHotkeyPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isRecordingHotkey || _manager is null) return;
        e.Handled = true;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Ignore pure modifier presses until main key arrives
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        if (key == Key.Escape)
        {
            _isRecordingHotkey = false;
            TxtHotkeyHint.Visibility = Visibility.Collapsed;
            UpdateHotkeyButtonVisual(_manager.Settings.Hotkeys.GetGesture(_selectedHotkeyAction));
            return;
        }

        if (key is Key.Back or Key.Delete)
        {
            _isRecordingHotkey = false;
            _manager.Settings.Hotkeys.SetGesture(_selectedHotkeyAction, string.Empty);
            _manager.SaveSettings();
            HotkeysChanged?.Invoke();
            TxtHotkeyHint.Visibility = Visibility.Collapsed;
            UpdateHotkeyButtonVisual(string.Empty);
            return;
        }

        string? keyName = FormatWpfKeyName(key);
        if (string.IsNullOrEmpty(keyName)) return;

        var mods = Keyboard.Modifiers;
        bool isFunctionKey = key is >= Key.F1 and <= Key.F24;
        if (mods == ModifierKeys.None && !isFunctionKey)
            return;

        var parts = new List<string>(4);
        if ((mods & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((mods & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((mods & ModifierKeys.Shift) != 0) parts.Add("Shift");
        if ((mods & ModifierKeys.Windows) != 0) parts.Add("Win");
        parts.Add(keyName);

        string gesture = string.Join("+", parts);
        if (!GlobalHotkeyService.IsValidGesture(gesture))
            return;

        var validation = Aeris.Core.Services.HotkeyRegistryPlanner.ValidateAssignment(
            _selectedHotkeyAction,
            gesture,
            _manager.Settings.Hotkeys.GetAllActiveGestures());

        if (validation.Conflict != Aeris.Core.Services.HotkeyConflictKind.None)
        {
            _isRecordingHotkey = false;
            UpdateHotkeyButtonVisual(_manager.Settings.Hotkeys.GetGesture(_selectedHotkeyAction));
            TxtHotkeyHint.Text = validation.Conflict == Aeris.Core.Services.HotkeyConflictKind.ReservedByWindows
                ? Loc.Current.HotkeyReservedHint
                : Loc.Current.HotkeyDuplicateHint(Loc.Current.FormatHotkeyAction(validation.ConflictingAction ?? HotkeyActionKind.CycleListeningMode));
            TxtHotkeyHint.Foreground = (Brush)Application.Current.Resources["BatteryRedBrush"];
            TxtHotkeyHint.Visibility = Visibility.Visible;
            return;
        }

        string prevGesture = _manager.Settings.Hotkeys.GetGesture(_selectedHotkeyAction);
        _manager.Settings.Hotkeys.SetGesture(_selectedHotkeyAction, validation.NormalizedGesture);
        bool registered = HotkeysChanged?.Invoke() ?? true;

        _isRecordingHotkey = false;
        if (registered)
        {
            _manager.SaveSettings();
            TxtHotkeyHint.Visibility = Visibility.Collapsed;
            UpdateHotkeyButtonVisual(validation.NormalizedGesture);
        }
        else
        {
            _manager.Settings.Hotkeys.SetGesture(_selectedHotkeyAction, prevGesture);
            HotkeysChanged?.Invoke();
            UpdateHotkeyButtonVisual(prevGesture);
            TxtHotkeyHint.Text = Loc.Current.HotkeyConflictHint;
            TxtHotkeyHint.Foreground = (Brush)Application.Current.Resources["BatteryRedBrush"];
            TxtHotkeyHint.Visibility = Visibility.Visible;
        }
    }

    private static string? FormatWpfKeyName(Key key) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString(),
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => $"Num{key - Key.NumPad0}",
        >= Key.F1 and <= Key.F24 => key.ToString(),
        Key.Space => "Space",
        Key.Tab => "Tab",
        Key.Insert => "Insert",
        Key.Home => "Home",
        Key.End => "End",
        Key.PageUp => "PageUp",
        Key.PageDown => "PageDown",
        Key.Up => "Up",
        Key.Down => "Down",
        Key.Left => "Left",
        Key.Right => "Right",
        Key.Pause => "Pause",
        Key.Add => "Num+",
        Key.Subtract => "Num-",
        Key.Multiply => "Num*",
        Key.Divide => "Num/",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemOpenBrackets => "[",
        Key.Oem6 => "]",
        Key.Oem1 => ";",
        Key.OemQuotes => "'",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemQuestion => "/",
        Key.Oem3 => "`",
        Key.Oem5 => "\\",
        _ => null
    };

    private void UpdateFindMyButtons()
    {
        var loc = Loc.Current;
        bool playing = _manager?.IsFindMyPlaying == true;
        BtnFindLeft.Content = playing ? loc.FindMyStop : loc.FindMyLeft;
        BtnFindRight.Content = playing ? loc.FindMyStop : loc.FindMyRight;
        BtnFindBoth.Content = playing ? loc.FindMyStop : loc.FindMyBoth;
    }

    private async Task TriggerFindMyChannelAsync(FindMyChannel channel)
    {
        if (_manager is null) return;
        if (_manager.IsFindMyPlaying)
        {
            _manager.StopFindMySound();
            UpdateFindMyButtons();
            return;
        }
        var (started, safetyMsg) = await _manager.TryStartSafeFindMySoundAsync(channel);
        if (!started && !string.IsNullOrWhiteSpace(safetyMsg))
        {
            TxtDevFeedback.Text = safetyMsg;
            TxtDevFeedback.Visibility = Visibility.Visible;
            TxtPreCallResult.Text = safetyMsg;
            TxtPreCallResult.Visibility = Visibility.Visible;
        }
        UpdateFindMyButtons();
    }

    private void OnFindLeftClick(object sender, RoutedEventArgs e) => _ = TriggerFindMyChannelAsync(FindMyChannel.Left);
    private void OnFindRightClick(object sender, RoutedEventArgs e) => _ = TriggerFindMyChannelAsync(FindMyChannel.Right);
    private void OnFindBothClick(object sender, RoutedEventArgs e) => _ = TriggerFindMyChannelAsync(FindMyChannel.Both);

    private void OnRenameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnRenameSaveClick(sender, e);
            e.Handled = true;
        }
    }

    private async void OnRenameSaveClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        string name = (TxtRenameInput.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        BtnRenameSave.IsEnabled = false;
        try
        {
            bool ok = await _manager.RenameDeviceAsync(name);
            if (ok)
            {
                TxtRenameStatus.Text = Loc.Current.RenameSavedHint;
                TxtRenameStatus.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            BtnRenameSave.IsEnabled = _manager.CurrentState.IsAdvancedControlAvailable;
        }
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

    private void OnToggleScenariosAccordion(object sender, MouseButtonEventArgs e)
    {
        _isScenariosOpen = !_isScenariosOpen;
        if (_isScenariosOpen)
        {
            ScenariosPanel.Visibility = Visibility.Visible;
            RefreshAutomationAuditAndSessions();
        }
        AnimateAccordion(_isScenariosOpen, ScenariosPanel, _scenariosChevronAngle, _scenariosPanelOpacity, _scenariosPanelY);
    }

    private void OnToggleAudioPipelineAccordion(object sender, MouseButtonEventArgs e)
    {
        _isAudioPipelineOpen = !_isAudioPipelineOpen;
        if (_isAudioPipelineOpen)
        {
            AudioPipelinePanel.Visibility = Visibility.Visible;
            RefreshAudioPipelineSection();
        }
        AnimateAccordion(_isAudioPipelineOpen, AudioPipelinePanel, _audioChevronAngle, _audioPanelOpacity, _audioPanelY);
    }

    private void OnTogglePairingGuide(object sender, MouseButtonEventArgs e)
    {
        _isPairingGuideOpen = !_isPairingGuideOpen;
        PairingGuidePanel.Visibility = _isPairingGuideOpen ? Visibility.Visible : Visibility.Collapsed;
        PairingGuideChevronRotate.Angle = _isPairingGuideOpen ? 90.0 : 0.0;
    }

    private static void AnimateAccordion(bool isOpen, UIElement panel, SpringValue chevron, SpringValue opacity, SpringValue y)
    {
        if (SpringScheduler.ShouldReduceMotion)
        {
            chevron.SnapTo(isOpen ? 90.0 : 0.0);
            opacity.SnapTo(isOpen ? 1.0 : 0.0);
            y.SnapTo(0.0);
            panel.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            chevron.SetTarget(isOpen ? 90.0 : 0.0);
            if (isOpen) y.SnapTo(-6.0);
            opacity.SetTarget(isOpen ? 1.0 : 0.0);
            y.SetTarget(isOpen ? 0.0 : -4.0);
        }
    }

    private void OnToggleDevDiagnostics(object sender, MouseButtonEventArgs e)
    {
        _isDevOpen = !_isDevOpen;
        if (_isDevOpen)
        {
            DevDiagnosticsPanel.Visibility = Visibility.Visible;
            if (_manager is not null)
                RefreshAboutSection(_manager.CurrentState);
        }

        if (SpringScheduler.ShouldReduceMotion)
        {
            _devChevronAngle.SnapTo(_isDevOpen ? 90.0 : 0.0);
            _devPanelOpacity.SnapTo(_isDevOpen ? 1.0 : 0.0);
            _devPanelY.SnapTo(0.0);
            DevDiagnosticsPanel.Visibility = _isDevOpen ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            _devChevronAngle.SetTarget(_isDevOpen ? 90.0 : 0.0);
            if (_isDevOpen) _devPanelY.SnapTo(-6.0);
            _devPanelOpacity.SetTarget(_isDevOpen ? 1.0 : 0.0);
            _devPanelY.SetTarget(_isDevOpen ? 0.0 : -4.0);
        }
    }

    private void OnDevCopyClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        var diag = _manager.GetServiceDiagnostics();
        var st = _manager.CurrentState;
        var cd = st.ConversationDiagnostics;
        string report =
            $"Aeris v{CurrentAppVersion} ({Environment.OSVersion})\n" +
            $"Device: {st.ResolvedModel} (FW={st.FirmwareVersion ?? "n/a"}, VID=0x{st.VendorId:X4}, PID=0x{st.ProductId:X4})\n" +
            $"Service: {diag.ServiceStatus} ({diag.ServiceDetail})\n" +
            $"Adapter: {diag.AdapterFriendlyName}\n" +
            $"Original Driver: {diag.OriginalDriverInf}\n" +
            $"usbip-win2: {(diag.IsUsbIpInstalled ? "Installed" : "Missing")}\n" +
            $"AAP Channel: {(diag.IsAapChannelConnected ? "Connected" : $"Disconnected ({diag.LastAapError})")}\n" +
            $"Switches: Conv={st.ConversationAwarenessSync.Status}({st.EffectiveConversationAwareness}), PersVol={st.PersonalizedVolumeSync.Status}({st.EffectivePersonalizedVolume}), OneBud={st.OneBudAncSync.Status}({st.EffectiveOneBudAnc}), AllowOff={st.AllowOffSync.Status}({st.EffectiveAllowOff}), Mic={st.MicrophoneModeSync.Status}({st.EffectiveMicrophoneMode})\n" +
            $"Conversation 0x28/0x4B: sent={cd.Last0x28SentAtUtc?.ToString("O") ?? "never"}, writeOk={cd.Last0x28WriteSucceeded?.ToString() ?? "n/a"}, reported={cd.Last0x28ReportedValue?.ToString() ?? "n/a"}, 0x4BCount={cd.Level0x4BCount}, lastLevel={cd.Last0x4BLevel?.ToString() ?? "n/a"}, state={cd.EpisodeState}, bound={cd.IsEndpointBound}, skip={cd.LastSkipReason ?? "none"}, result={cd.LastVolumeApplyResult ?? "none"}";
        try
        {
            Clipboard.SetText(report);
            TxtDevFeedback.Text = Loc.Current.DevCopiedHint;
            TxtDevFeedback.Visibility = Visibility.Visible;
        }
        catch { }
    }

    private void OnOpenDeveloperClick(object sender, MouseButtonEventArgs e) => OpenUrl(GitHubDevUrl);
    private void OnOpenGitHubClick(object sender, MouseButtonEventArgs e) => OpenUrl(GitHubRepoUrl);

    private void OnUpdateStatusClick(object sender, MouseButtonEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_latestReleaseUrl))
            OpenUrl(_latestReleaseUrl);
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        var loc = Loc.Current;
        BtnCheckUpdates.IsEnabled = false;
        BtnCheckUpdates.Content = loc.AboutAppChecking;
        TxtUpdateStatus.Visibility = Visibility.Collapsed;
        _latestReleaseUrl = null;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, GitHubReleasesApi);
            req.Headers.UserAgent.ParseAdd($"Aeris/{CurrentAppVersion}");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await UpdateHttp.SendAsync(req);
            resp.EnsureSuccessStatusCode();
            string json = await resp.Content.ReadAsStringAsync();

            var channel = _manager?.Settings.UpdateChannel ?? UpdateChannel.Stable;
            var svcVer = AerisServicePipes.QueryServiceVersion();
            var parsed = Aeris.Core.Services.UpdateVerificationService.ParseGitHubReleaseJson(
                json, CurrentAppVersion, channel, svcVer.Ok ? svcVer.ProtocolVersion : (ushort)0);

            if (parsed.UpdateAvailable)
            {
                _latestReleaseUrl = parsed.ReleasePageUrl;
                string shaNote = !string.IsNullOrWhiteSpace(parsed.InstallerAsset?.ExpectedSha256Hex)
                    ? (loc.IsEn ? " • SHA-256 listed" : " • SHA-256 указан")
                    : string.Empty;
                TxtUpdateStatus.Text = $"{loc.AboutAppUpdateAvailable}: v{parsed.LatestVersion}{(parsed.IsPrerelease ? " (beta)" : "")}{shaNote} →";
                TxtUpdateStatus.Foreground = (Brush)Application.Current.Resources["AccentBrush"];
            }
            else
            {
                TxtUpdateStatus.Text = $"{loc.AboutAppUpToDate} (v{CurrentAppVersion}) • {parsed.CompatibilityNote}";
                TxtUpdateStatus.Foreground = (Brush)Application.Current.Resources["BatteryGreenBrush"];
            }
            TxtUpdateStatus.Visibility = Visibility.Visible;
        }
        catch
        {
            TxtUpdateStatus.Text = loc.AboutAppUpdateFailed;
            TxtUpdateStatus.Foreground = (Brush)Application.Current.Resources["SecondaryTextBrush"];
            TxtUpdateStatus.Visibility = Visibility.Visible;
        }
        finally
        {
            BtnCheckUpdates.IsEnabled = true;
            BtnCheckUpdates.Content = Loc.Current.AboutAppCheckUpdates;
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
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

    // ─────────────────────────── Stage 4 (W11-W17) Audio & Mic Pipeline ───────────────────────────

    private void RefreshAudioPipelineSection()
    {
        if (_manager is null) return;
        bool en = Loc.Current.IsEn;
        var pair = _manager.GetActivePairSettings();

        HdrAudioPipeline.Text = en ? "Microphone, DSP & Tools" : "Микрофон, DSP и инструменты";
        TxtAudioSummary.Text = pair.MicRoutingMode switch
        {
            MicRoutingMode.HandsFreeNative => "HFP",
            MicRoutingMode.ExternalMic => en ? "External" : "Внешн.",
            MicRoutingMode.VirtualMicExperimental => "Virt.",
            _ => en ? "Auto" : "Авто"
        };
        LblMicRoute.Text = en ? "Microphone Route" : "Маршрут микрофона";
        if (ComboMicRoute.Items.Count >= 4)
        {
            ((ComboBoxItem)ComboMicRoute.Items[0]).Content = en ? "Automatic" : "Авто";
            ((ComboBoxItem)ComboMicRoute.Items[1]).Content = "Hands-Free (Windows)";
            ((ComboBoxItem)ComboMicRoute.Items[2]).Content = en ? "External Mic" : "Внешний микрофон";
            ((ComboBoxItem)ComboMicRoute.Items[3]).Content = en ? "Virtual Mic (Exp.)" : "Вирт. мик. (эксп.)";
        }
        LblExternalMic.Text = en ? "External Microphone" : "Внешний микрофон";
        LblMicDspMode.Text = en ? "Voice Processing" : "Обработка голоса";
        if (ComboMicDspMode.Items.Count >= 4)
        {
            ((ComboBoxItem)ComboMicDspMode.Items[0]).Content = en ? "Raw (Bypass)" : "Raw (без обработки)";
            ((ComboBoxItem)ComboMicDspMode.Items[1]).Content = en ? "Standard DSP" : "Стандартный DSP";
            ((ComboBoxItem)ComboMicDspMode.Items[2]).Content = en ? "Voice Isolation" : "Изоляция голоса";
            ((ComboBoxItem)ComboMicDspMode.Items[3]).Content = en ? "Wide Spectrum" : "Широкий спектр";
        }
        LblVoiceEnhance.Text = en ? "Voice Enhancement (48 kHz DSP)" : "Улучшение голоса (DSP 48 кГц)";
        LblLowAudioLatency.Text = en ? "Low Audio Latency" : "Низкая задержка звука";
        LblLowMicLatency.Text = en ? "Low Mic Latency (30m cap)" : "Прогрев микрофона (лимит 30м)";
        LblHdVoiceExp.Text = en ? "HD Voice eSCO (Experimental)" : "HD Voice eSCO (эксп.)";
        LblAudioMixer.Text = en ? "Device Audio Mixer" : "Микшер источников";
        ChkMicNs.Content = en ? "Noise Supp." : "Шумодав";
        ChkMicLimiter.Content = en ? "Limiter" : "Лимитер";

        SelectComboByTag(ComboMicRoute, pair.MicRoutingMode.ToString());
        SelectComboByTag(ComboMicDspMode, pair.MicDspMode.ToString());

        bool showExt = pair.MicRoutingMode == MicRoutingMode.ExternalMic;
        RowExternalMic.Visibility = showExt ? Visibility.Visible : Visibility.Collapsed;
        DivExternalMic.Visibility = showExt ? Visibility.Visible : Visibility.Collapsed;
        if (showExt)
        {
            ComboExternalMic.Items.Clear();
            int sel = -1;
            var caps = _manager.MicRouting.EnumerateCaptureDevices();
            for (int i = 0; i < caps.Count; i++)
            {
                var c = caps[i];
                ComboExternalMic.Items.Add(new ComboBoxItem { Tag = c.DeviceId, Content = c.FriendlyName });
                if (string.Equals(c.DeviceId, pair.ExternalMicDeviceId, StringComparison.OrdinalIgnoreCase))
                    sel = i;
            }
            if (sel >= 0) ComboExternalMic.SelectedIndex = sel;
        }

        ChkMicHpf.IsChecked = pair.MicHighPassFilter;
        ChkMicNs.IsChecked = pair.MicBackgroundSuppression;
        ChkMicAgc.IsChecked = pair.MicAutoLevelAgc;
        ChkMicLimiter.IsChecked = pair.MicPeakLimiter;
        ToggleLowAudioLatency.IsChecked = pair.LowAudioLatencyEnabled;
        ToggleLowMicLatency.IsChecked = pair.LowMicLatencyEnabled;
        ToggleHdVoiceExp.IsChecked = pair.HdVoiceExperimentalEnabled;
        ToggleAudioMixer.IsChecked = pair.AudioMixerEnabled;

        var route = _manager.GetCurrentMicRouteDecision();
        var snap = _manager.MicPipeline.GetSnapshot();
        var ll = _manager.LowLatency.Snapshot;
        string dspSummary = snap.DspMetrics.FramesProcessed > 0
            ? $" | DSP p50={snap.DspMetrics.P50Microseconds:F0}us p95={snap.DspMetrics.P95Microseconds:F0}us"
            : string.Empty;
        string llSummary = ll.AudioKeepAliveRunning
            ? (en ? " | Audio keep-alive ON" : " | Аудио активно")
            : string.Empty;
        TxtMicPipelineStatus.Text = $"{route.EffectiveRouteLabel}{dspSummary}{llSummary}" +
            (string.IsNullOrWhiteSpace(route.WarningReason) ? string.Empty : $"\n{route.WarningReason}");

        RebuildMixerSourcesPanel(pair, en);
        RefreshStage6ToolsSection(en);
    }

    private void RefreshStage6ToolsSection(bool en)
    {
        if (_manager is null) return;
        var link = _manager.GetLinkQualitySnapshot();
        TxtLinkQuality.Text = en
            ? $"Link: {link.ActiveAudioPath} • {(link.SampleRateHz > 0 ? $"{link.SampleRateHz} Hz {link.Channels}ch" : "—")} • Codec: {link.CodecStatus}"
            : $"Связь: {link.ActiveAudioPath} • {(link.SampleRateHz > 0 ? $"{link.SampleRateHz} Гц {link.Channels}к" : "—")} • Кодек: {link.CodecStatus}";

        BtnPreCallCheck.Content = en ? "Pre-Call Check" : "Перед звонком";
        BtnVoiceTestRaw.Content = en ? "Test Raw (RAM)" : "Тест Raw (RAM)";
        BtnVoiceTestDsp.Content = en ? "Test DSP (RAM)" : "Тест DSP (RAM)";
        LblGameChatBalance.Text = en ? "Game / Chat Balance" : "Баланс Игра / Чат";
        LblSleepTimer.Text = en ? "Sleep Timer" : "Таймер сна";
        BtnSleepTimerCancel.Content = en ? "Stop" : "Стоп";
        BtnExportConfig.Content = en ? "Export JSON" : "Экспорт JSON";
        BtnImportConfig.Content = en ? "Import JSON" : "Импорт JSON";
        BtnClearStats.Content = en ? "Clear Stats" : "Очистить стат.";
        BtnDevSelfDiag.Content = en ? "Check Connection" : "Проверить связь";
        BtnDevConvVoiceTest.Content = en ? "Test Voice 0x4B" : "Тест голоса 0x4B";

        var st = _manager.SleepTimer;
        ValSleepTimer.Text = st.IsActive && st.EndAtUtc.HasValue
            ? $"{Math.Max(1, (int)Math.Ceiling((st.EndAtUtc.Value - DateTimeOffset.UtcNow).TotalMinutes))}m"
            : (en ? "Off" : "Выкл.");

        var fc = _manager.GetBatteryForecast();
        var recent = _manager.UsageHistory.GetRecentDays(1).FirstOrDefault();
        int wearMin = recent is not null ? (int)Math.Round(recent.WearSeconds / 60.0) : 0;
        string lastSeen = _manager.LastSeenConnectedUtc.HasValue
            ? _manager.LastSeenConnectedUtc.Value.ToLocalTime().ToString("HH:mm")
            : "—";
        TxtBatteryUsageSummary.Text = en
            ? $"Forecast: {fc.StatusText} • Today wear: {wearMin}m • Last seen: {lastSeen}"
            : $"Прогноз: {fc.StatusText} • Ношение сегодня: {wearMin} мин • Посл. связь: {lastSeen}";
    }

    private void OnPreCallCheckClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        var rep = _manager.GetPreCallCheckReport();
        TxtPreCallResult.Text = $"{rep.SummaryStatus} | Out: {rep.OutputEndpoint} | In: {rep.InputRoute} | DSP: {rep.ActiveDspChain}";
        TxtPreCallResult.Visibility = Visibility.Visible;
    }

    private async void OnVoiceTestRawClick(object sender, RoutedEventArgs e) => await RunVoiceTestUiAsync(applyDsp: false);
    private async void OnVoiceTestDspClick(object sender, RoutedEventArgs e) => await RunVoiceTestUiAsync(applyDsp: true);

    private async Task RunVoiceTestUiAsync(bool applyDsp)
    {
        if (_manager is null) return;
        BtnVoiceTestRaw.IsEnabled = false;
        BtnVoiceTestDsp.IsEnabled = false;
        TxtPreCallResult.Text = Loc.Current.IsEn ? "Recording 1.5s into RAM (never saved to disk)..." : "Запись 1.5с в RAM (на диск не сохраняется)...";
        TxtPreCallResult.Visibility = Visibility.Visible;
        try
        {
            var (_, msg) = await _manager.RunInMemoryVoiceTestAsync(applyDsp);
            TxtPreCallResult.Text = msg;
        }
        finally
        {
            BtnVoiceTestRaw.IsEnabled = true;
            BtnVoiceTestDsp.IsEnabled = true;
        }
    }

    private void OnGameChatBalanceChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading || _manager is null) return;
        int v = (int)Math.Round(e.NewValue);
        bool en = Loc.Current.IsEn;
        ValGameChatBalance.Text = Math.Abs(v) < 4
            ? (en ? "Center" : "Центр")
            : v < 0 ? $"{(en ? "Game" : "Игра")} {Math.Abs(v)}%" : $"{(en ? "Chat" : "Чат")} {v}%";
        _manager.ApplyGameChatBalance(v / 100f);
    }

    private void OnSleepTimer15Click(object sender, RoutedEventArgs e) => StartSleepTimerMinutes(15);
    private void OnSleepTimer30Click(object sender, RoutedEventArgs e) => StartSleepTimerMinutes(30);
    private void OnSleepTimer60Click(object sender, RoutedEventArgs e) => StartSleepTimerMinutes(60);

    private void StartSleepTimerMinutes(int min)
    {
        if (_manager is null) return;
        _manager.SleepTimer.StartMinutes(min, DateTimeOffset.UtcNow);
        RefreshStage6ToolsSection(Loc.Current.IsEn);
    }

    private void OnSleepTimerCancelClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        if (_manager.SleepTimer.Cancel())
            _manager.SessionController.RestoreTargetedConversationDucks();
        RefreshStage6ToolsSection(Loc.Current.IsEn);
    }

    private void OnExportConfigClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        try
        {
            string json = _manager.ExportSanitizedConfigJson();
            Clipboard.SetText(json);
            TxtConfigStatus.Text = Loc.Current.IsEn
                ? "Sanitized config JSON copied to clipboard (MACs, serials, keys, HR excluded)."
                : "Обезличенный JSON конфига скопирован в буфер (MAC, серийники, ключи и пульс исключены).";
            TxtConfigStatus.Visibility = Visibility.Visible;
        }
        catch { }
    }

    private void OnImportConfigClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        try
        {
            string json = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
            if (_manager.TryImportSanitizedConfigJson(json, out string? err))
            {
                TxtConfigStatus.Text = Loc.Current.IsEn
                    ? "Imported config from clipboard cleanly (previous config backed up)."
                    : "Конфиг из буфера успешно импортирован (создан резервный снимок).";
                RefreshUI();
            }
            else
            {
                TxtConfigStatus.Text = err ?? "Invalid JSON in clipboard.";
            }
            TxtConfigStatus.Visibility = Visibility.Visible;
        }
        catch { }
    }

    private void OnClearStatsClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        _manager.BatteryForecast.ClearHistory();
        _manager.UsageHistory.ClearAll();
        TxtConfigStatus.Text = Loc.Current.IsEn ? "Local forecast and usage history cleared." : "Локальный прогноз и история очищены.";
        TxtConfigStatus.Visibility = Visibility.Visible;
        RefreshStage6ToolsSection(Loc.Current.IsEn);
    }

    private void OnDevSelfDiagClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        var report = _manager.RunSelfDiagnostics();
        try { Clipboard.SetText(report.SanitizedPlainText); } catch { }
        TxtDevFeedback.Text = report.SanitizedPlainText;
        TxtDevFeedback.Visibility = Visibility.Visible;
    }

    private async void OnDevConvVoiceTestClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        bool en = Loc.Current.IsEn;
        _manager.SelfDiagnostics.BeginConversationVoiceTest(_manager.CurrentState.ConversationDiagnostics);
        TxtDevFeedback.Text = en ? "Say a few words now... checking live 0x4B packets (5s)." : "Скажите пару слов... проверяю пакеты 0x4B (5с).";
        TxtDevFeedback.Visibility = Visibility.Visible;
        await Task.Delay(5000);
        var (_, msg) = _manager.SelfDiagnostics.EvaluateConversationVoiceTest(_manager.CurrentState, en);
        TxtDevFeedback.Text = msg;
    }

    private void RebuildMixerSourcesPanel(PairProfileSettings pair, bool en)
    {
        MixerSourcesPanel.Children.Clear();
        if (!pair.AudioMixerEnabled || _manager is null)
            return;

        var candidates = _manager.GetMixerCandidates();
        if (candidates.Count == 0)
        {
            MixerSourcesPanel.Children.Add(new TextBlock
            {
                Text = en ? "No extra audio sources found." : "Дополнительные аудиоисточники не найдены.",
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["SecondaryTextBrush"],
                Margin = new Thickness(0, 2, 0, 2)
            });
            return;
        }

        foreach (var cand in candidates.Take(6))
        {
            if (cand.IsTargetAirPodsOutput) continue; // Feedback loop protection
            var pref = pair.AudioMixerSources.FirstOrDefault(x => string.Equals(x.DeviceId, cand.DeviceId, StringComparison.OrdinalIgnoreCase));
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });

            var chk = new CheckBox
            {
                Content = (cand.IsOutputLoopback ? "[Loop] " : "[Mic] ") + cand.FriendlyName,
                IsChecked = pref?.Enabled == true,
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            chk.Click += (_, _) =>
            {
                if (_isLoading || _manager is null) return;
                _manager.TryToggleMixerSource(cand.DeviceId, cand.FriendlyName, cand.IsOutputLoopback, chk.IsChecked == true, out _);
                RefreshAudioPipelineSection();
            };

            var sl = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = Math.Round((pref?.Gain01 ?? 0.15f) * 100.0),
                IsEnabled = pref?.Enabled == true,
                VerticalAlignment = VerticalAlignment.Center
            };
            sl.ValueChanged += (_, args) =>
            {
                if (_isLoading || _manager is null) return;
                _manager.SetMixerSourceGain(cand.DeviceId, (float)(args.NewValue / 100.0));
            };

            Grid.SetColumn(chk, 0);
            Grid.SetColumn(sl, 1);
            row.Children.Add(chk);
            row.Children.Add(sl);
            MixerSourcesPanel.Children.Add(row);
        }
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item && string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    private void OnMicRouteChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboMicRoute.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<MicRoutingMode>(item.Tag?.ToString(), out var mode))
        {
            var pair = _manager.GetActivePairSettings();
            pair.MicRoutingMode = mode;
            pair.VirtualMicExperimentalOptIn = mode == MicRoutingMode.VirtualMicExperimental;
            _manager.SaveSettings();
            RefreshAudioPipelineSection();
        }
    }

    private void OnExternalMicChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboExternalMic.SelectedItem is ComboBoxItem item)
        {
            _manager.GetActivePairSettings().ExternalMicDeviceId = item.Tag?.ToString();
            _manager.SaveSettings();
            RefreshAudioPipelineSection();
        }
    }

    private void OnMicDspModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboMicDspMode.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<MicDspModePreference>(item.Tag?.ToString(), out var mode))
        {
            _manager.GetActivePairSettings().MicDspMode = mode;
            _manager.SaveSettings();
            RefreshAudioPipelineSection();
        }
    }

    private void OnMicEnhanceChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        var pair = _manager.GetActivePairSettings();
        pair.MicHighPassFilter = ChkMicHpf.IsChecked == true;
        pair.MicBackgroundSuppression = ChkMicNs.IsChecked == true;
        pair.MicAutoLevelAgc = ChkMicAgc.IsChecked == true;
        pair.MicPeakLimiter = ChkMicLimiter.IsChecked == true;
        _manager.SaveSettings();
        RefreshAudioPipelineSection();
    }

    private void OnLowAudioLatencyToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.GetActivePairSettings().LowAudioLatencyEnabled = ToggleLowAudioLatency.IsChecked == true;
        _manager.SaveSettings();
        RefreshAudioPipelineSection();
    }

    private void OnLowMicLatencyToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.GetActivePairSettings().LowMicLatencyEnabled = ToggleLowMicLatency.IsChecked == true;
        _manager.SaveSettings();
        RefreshAudioPipelineSection();
    }

    private void OnHdVoiceExpToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        var pair = _manager.GetActivePairSettings();
        bool on = ToggleHdVoiceExp.IsChecked == true;
        pair.HdVoiceExperimentalEnabled = on;
        if (on) pair.DisableWindowsHandsFree = true;
        _manager.SaveSettings();
        RefreshAudioPipelineSection();
    }

    private void OnAudioMixerToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.GetActivePairSettings().AudioMixerEnabled = ToggleAudioMixer.IsChecked == true;
        _manager.SaveSettings();
        RefreshAudioPipelineSection();
    }

    // ─────────────────────────── Stage 5 (W19-W21) Hearing Assist, Heart Rate & Updates ───────────────────────────

    private void RefreshHearingAndHeartRateSection()
    {
        if (_manager is null) return;
        bool en = Loc.Current.IsEn;
        var st = _manager.CurrentState;
        var caps = _manager.GetHardwareCapabilities();

        bool showHa = st.IsConnected && st.HearingAidEnrolled == true;
        bool showMa = st.IsConnected && st.HasMediaAssistRecord && st.MediaAssistEnrolled == true;
        bool showHr = st.IsConnected && caps.SupportsHeartRate;

        PanelHearingAndSensors.Visibility = (showHa || showMa || showHr) ? Visibility.Visible : Visibility.Collapsed;
        HdrHearingAndSensors.Text = en ? "HEARING & SENSORS" : "СЛУХ И ДАТЧИКИ";

        RowHearingAid.Visibility = showHa ? Visibility.Visible : Visibility.Collapsed;
        if (showHa)
        {
            LblHearingAid.Text = en ? "Hearing Aid (0x2C)" : "Слуховой аппарат (0x2C)";
            ToggleHearingAid.IsChecked = st.HearingAidEnabled == true;
        }

        RowMediaAssistCalls.Visibility = showMa ? Visibility.Visible : Visibility.Collapsed;
        RowMediaAssistMedia.Visibility = showMa ? Visibility.Visible : Visibility.Collapsed;
        if (showMa)
        {
            LblMediaAssistCalls.Text = en ? "Media Assist: Calls" : "Media Assist: звонки";
            LblMediaAssistMedia.Text = en ? "Media Assist: Media" : "Media Assist: медиа";
            ToggleMediaAssistCalls.IsChecked = st.MediaAssistCallsEnabled == true;
            ToggleMediaAssistMedia.IsChecked = st.MediaAssistMediaEnabled == true;
        }

        RowHeartRate.Visibility = showHr ? Visibility.Visible : Visibility.Collapsed;
        if (showHr)
        {
            LblHeartRateTitle.Text = en ? "Heart Rate (AirPods Pro 3)" : "Пульс (AirPods Pro 3)";
            BtnToggleHeartRate.Content = st.HeartRateSessionActive
                ? (en ? "Stop" : "Стоп")
                : (en ? "Start" : "Начать");
            if (st.HeartRateSessionActive && st.HeartRateBpm.HasValue)
            {
                bool stale = !st.HeartRateUpdatedAtUtc.HasValue || (DateTimeOffset.UtcNow - st.HeartRateUpdatedAtUtc.Value).TotalSeconds > 6;
                string conf = st.HeartRateConfidence.HasValue ? $"{st.HeartRateConfidence.Value * 100 / 255}%" : "—";
                TxtHeartRateReading.Text = stale
                    ? (en ? "No recent signal (check bud fit). Not a medical device." : "Нет свежего сигнала (проверьте посадку). Не медицинский прибор.")
                    : $"{st.HeartRateBpm.Value} BPM ({(en ? "confidence" : "уверенность")} {conf}, {st.HeartRateUpdatedAtUtc:HH:mm:ss}) • {(en ? "Not a medical device" : "Не мед. прибор")}";
            }
            else if (st.HeartRateSessionActive)
            {
                TxtHeartRateReading.Text = en ? "Measuring... waiting for optical sensor signal." : "Измерение... ожидание сигнала датчика.";
            }
            else
            {
                TxtHeartRateReading.Text = en
                    ? "Not a medical device. Readings stay in RAM only and are never saved or logged."
                    : "Не медицинский прибор. Данные только в памяти и не сохраняются.";
            }
        }
    }

    private async void OnHearingAidToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        await _manager.SetHearingAidEnabledAsync(ToggleHearingAid.IsChecked == true);
        RefreshHearingAndHeartRateSection();
    }

    private async void OnMediaAssistToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        await _manager.SetMediaAssistFlagsAsync(ToggleMediaAssistCalls.IsChecked == true, ToggleMediaAssistMedia.IsChecked == true);
        RefreshHearingAndHeartRateSection();
    }

    private async void OnToggleHeartRateClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        if (_manager.CurrentState.HeartRateSessionActive)
            await _manager.StopHeartRateSessionAsync();
        else
            await _manager.StartHeartRateSessionAsync();
        RefreshHearingAndHeartRateSection();
    }

    private void OnUpdateChannelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        if (ComboUpdateChannel.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<UpdateChannel>(item.Tag?.ToString(), out var ch))
        {
            _manager.Settings.UpdateChannel = ch;
            _manager.SaveSettings();
        }
    }
}

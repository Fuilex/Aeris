using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.Core.Models;
using Aeris.Windows.Services;

namespace Aeris.App.Views;

public partial class EqualizerView : UserControl
{
    private AirPodsManager? _manager;
    private readonly SpringValue _customRevealOpacity = new(0.0, 1.0, 0.24);
    private readonly SpringValue _customRevealY = new(14.0, 0.88, 0.30);
    private readonly DispatcherTimer _mediaPollTimer;
    private readonly DispatcherTimer _spectrumIdleTimer;
    private readonly AudioSpectrumService _spectrumService = new();
    private readonly float[] _spectrumBuffer = new float[AudioSpectrumService.BarCount];

    private bool _isCustomVisible;
    private bool _isActive;
    private bool _isRenderHooked;
    private TimeSpan _lastSpectrumRenderTime = TimeSpan.MinValue;
    private byte[]? _lastThumbBytes;
    private string? _lastTrackKey;

    public event EventHandler? BackRequested;
    public event EventHandler? VisualStateChanged;

    public bool IsAnimating => EqGraph.IsAnimating;

    public int TryGetGlassHandles(Visual viewportRoot, Span<Aeris.App.Controls.EqGlassHandleDescriptor> destination) =>
        EqGraph.TryGetGlassHandles(viewportRoot, destination);

    public EqualizerView()
    {
        InitializeComponent();

        SpringInteraction.AttachPressScale(BackButton, 0.90);
        SpringInteraction.AttachPressScale(BtnMediaPlayPause, 0.90);
        SpringInteraction.AttachPressScale(BtnReset, 0.97);

        _customRevealOpacity.Updated = (o, _) =>
        {
            double clamped = Math.Clamp(o, 0.0, 1.0);
            CustomSection.Opacity = clamped;
            if (!_isCustomVisible && clamped <= 0.02)
                CustomSection.Visibility = Visibility.Collapsed;
        };
        _customRevealY.Updated = (y, _) => CustomSectionY.Y = y;

        EqGraph.BandsChanged += OnGraphBandsChanged;
        EqGraph.VisualStateChanged += (_, _) => VisualStateChanged?.Invoke(this, EventArgs.Empty);

        _mediaPollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _mediaPollTimer.Tick += async (_, _) => await RefreshNowPlayingAsync();

        // Low-overhead idle probe (100 ms) wakes native 60-240 Hz CompositionTarget.Rendering the instant audio plays
        _spectrumIdleTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, OnSpectrumIdleProbe, Dispatcher);
        _spectrumIdleTimer.Stop();

        IsVisibleChanged += (_, _) => UpdateSpectrumCaptureState();
        Unloaded += (_, _) =>
        {
            StopSpectrumRendering();
            _spectrumIdleTimer.Stop();
            _spectrumService.Stop();
            EqGraph.ClearSpectrum();
        };
    }

    public void Bind(AirPodsManager manager)
    {
        _manager = manager;
        RefreshUI(_manager.CurrentState, animate: false);
    }

    public void SetActive(bool active)
    {
        _isActive = active;
        if (active)
        {
            _mediaPollTimer.Start();
            if (_manager is not null)
            {
                RefreshUI(_manager.CurrentState, animate: false);
                if (_manager.CurrentState.IsConnected && !_manager.CurrentState.IsAdvancedControlAvailable)
                    _ = _manager.ReconnectAapChannelAsync();
            }
            _ = RefreshNowPlayingAsync();
        }
        else
        {
            _mediaPollTimer.Stop();
        }
        UpdateSpectrumCaptureState();
    }

    private void UpdateSpectrumCaptureState()
    {
        bool shouldRun = _isActive && IsVisible && _isCustomVisible && _manager is not null;
        if (shouldRun && _manager is not null)
        {
            var st = _manager.CurrentState;
            _spectrumService.Start(st.ContainerId, st.FriendlyName);
            if (!_spectrumIdleTimer.IsEnabled)
                _spectrumIdleTimer.Start();
            // Immediately check if audio is already playing so bars wake on frame 1
            OnSpectrumIdleProbe(this, EventArgs.Empty);
        }
        else
        {
            StopSpectrumRendering();
            _spectrumIdleTimer.Stop();
            _spectrumService.Stop();
            EqGraph.ClearSpectrum();
        }
    }

    private void StartSpectrumRendering()
    {
        if (_isRenderHooked) return;
        _isRenderHooked = true;
        _lastSpectrumRenderTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnSpectrumRenderFrame;
    }

    private void StopSpectrumRendering()
    {
        if (!_isRenderHooked) return;
        _isRenderHooked = false;
        _lastSpectrumRenderTime = TimeSpan.MinValue;
        CompositionTarget.Rendering -= OnSpectrumRenderFrame;
    }

    private void OnSpectrumIdleProbe(object? sender, EventArgs e)
    {
        if (!_isActive || !IsVisible || !_isCustomVisible)
        {
            StopSpectrumRendering();
            return;
        }

        if (_spectrumService.TryCopySpectrum(_spectrumBuffer, out bool hasSignal) && (hasSignal || EqGraph.HasActiveSpectrum))
        {
            StartSpectrumRendering();
        }
    }

    private void OnSpectrumRenderFrame(object? sender, EventArgs e)
    {
        if (!_isActive || !IsVisible || !_isCustomVisible)
        {
            StopSpectrumRendering();
            return;
        }

        if (e is RenderingEventArgs rea)
        {
            if (rea.RenderingTime == _lastSpectrumRenderTime)
                return;
            _lastSpectrumRenderTime = rea.RenderingTime;
        }

        if (_spectrumService.TryCopySpectrum(_spectrumBuffer, out bool hasSignal))
        {
            EqGraph.UpdateSpectrum(_spectrumBuffer, hasSignal);
            if (!hasSignal && !EqGraph.HasActiveSpectrum)
            {
                // Fully collapsed back to flat blue dots — unhook VSync render loop for 0% idle GPU
                StopSpectrumRendering();
            }
        }
    }

    public void RefreshTheme() => EqGraph.RefreshTheme();

    internal void PrepareDocsPreview(bool isCustom, int low, int mid, int high, ReadOnlySpan<float> spectrum)
    {
        if (_manager is null) return;
        var st = _manager.CurrentState with
        {
            CustomEq = new CustomEqSettings(isCustom ? CustomEqMode.Custom : CustomEqMode.Recommended, low, mid, high),
            HasReceivedHardwareCustomEq = true
        };
        RefreshUI(st, animate: false);
        if (isCustom)
        {
            CustomSection.Visibility = Visibility.Visible;
            CustomSection.Opacity = 1.0;
            CustomSectionY.Y = 0.0;
            EqGraph.SetBands(low, mid, high, animate: false);
            EqGraph.SnapSpectrumForPreview(spectrum);
            EqGraph.SnapPreviewGrabForDocs(2);
            TxtMediaTitle.Text = "Midnight City";
            TxtMediaArtist.Text = "M83";
            MediaPlayPauseIcon.Data = (Geometry)Application.Current.Resources["IconPause"];
            MediaPlayPauseIcon.Margin = new Thickness(0);
        }
        else
        {
            EqGraph.ClearSpectrum();
        }
    }

    internal void StepDocsEqualizerFrame(double tSec, int low, int mid, int high, int grabbedBand)
    {
        float[] bars = new float[48];
        for (int i = 0; i < 48; i++)
        {
            double x = i / 47.0;
            double beat = 0.68 + 0.32 * Math.Sin(tSec * 7.2 + x * 2.1);
            double bass = Math.Exp(-Math.Pow((x - 0.14) / 0.14, 2)) * 0.84 * beat;
            double midP = Math.Exp(-Math.Pow((x - 0.48) / 0.18, 2)) * 0.58 * (0.72 + 0.28 * Math.Cos(tSec * 5.6 - x * 3.0));
            double hiP = Math.Exp(-Math.Pow((x - 0.80) / 0.15, 2)) * 0.66 * (0.65 + 0.35 * Math.Sin(tSec * 9.4 + i * 0.6));
            double ripple = 0.10 * Math.Sin(i * 1.35 + tSec * 6.0);
            bars[i] = (float)Math.Clamp(bass + midP + hiP + ripple, 0.06, 0.94);
        }
        EqGraph.SetBands(low, mid, high, animate: true);
        EqGraph.SnapSpectrumForPreview(bars);
        if (grabbedBand >= 0)
            EqGraph.SnapPreviewGrabForDocs(grabbedBand);
    }

    public void RefreshUI(AirPodsDeviceState state, bool animate = true)
    {
        if (_manager is null) return;

        var loc = Loc.Current;
        loc.Language = _manager.Settings.Language;

        TitleLabel.Text = loc.EqualizerTitle;
        LblRecommended.Text = loc.EqualizerRecommended;
        LblCustom.Text = loc.EqualizerCustom;
        TxtDescription.Text = loc.EqualizerDescription;
        TxtResetLabel.Text = loc.EqualizerReset;
        EqGraph.SetLabels(loc.EqualizerBandLow, loc.EqualizerBandMid, loc.EqualizerBandHigh);

        var support = _manager.GetCustomEqSupportStatus();
        bool canControl = state.IsConnected && state.IsAdvancedControlAvailable && support != CustomEqSupportStatus.UnsupportedModel;

        if (support == CustomEqSupportStatus.AapChannelRequired)
        {
            StatusNoticePill.Visibility = Visibility.Visible;
            TxtStatusNotice.Text = loc.EqualizerServiceRequiredHint;
        }
        else if (support == CustomEqSupportStatus.FirmwareUnconfirmed)
        {
            StatusNoticePill.Visibility = Visibility.Visible;
            string fwSuffix = !string.IsNullOrWhiteSpace(state.FirmwareVersion) ? $" ({state.FirmwareVersion})" : string.Empty;
            TxtStatusNotice.Text = loc.EqualizerFirmwareHint + fwSuffix;
        }
        else if (support == CustomEqSupportStatus.FirmwareHypothesis)
        {
            StatusNoticePill.Visibility = Visibility.Visible;
            string fwSuffix = !string.IsNullOrWhiteSpace(state.FirmwareVersion) ? $" ({state.FirmwareVersion})" : string.Empty;
            TxtStatusNotice.Text = loc.IsEn
                ? $"Firmware {state.FirmwareVersion} may support Custom EQ; awaiting AirPods 0x63 confirmation.{fwSuffix}"
                : $"Прошивка {state.FirmwareVersion} может поддерживать эквалайзер; ждём подтверждение 0x63 от AirPods.";
        }
        else
        {
            StatusNoticePill.Visibility = Visibility.Collapsed;
        }

        var eq = state.CustomEq.Clamped();
        bool isCustom = eq.IsCustom;

        CheckRecommended.Visibility = isCustom ? Visibility.Collapsed : Visibility.Visible;
        CheckCustom.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;

        RowRecommended.IsEnabled = canControl;
        RowCustom.IsEnabled = canControl;
        RowRecommended.Opacity = canControl ? 1.0 : 0.55;
        RowCustom.Opacity = canControl ? 1.0 : 0.55;

        EqGraph.SetInteractive(canControl && isCustom);
        EqGraph.SetBands(eq.Low, eq.Mid, eq.High, animate: animate);
        RefreshEqPresetsUi(canControl && isCustom, loc.IsEn);

        UpdateResetButtonState(eq.Low, eq.Mid, eq.High, canControl && isCustom);
        UpdateCustomSectionVisibility(isCustom, animate: animate);
        _spectrumService.UpdateTargetDevice(state.ContainerId, state.FriendlyName);
        UpdateSpectrumCaptureState();
    }

    private void UpdateCustomSectionVisibility(bool visible, bool animate)
    {
        _isCustomVisible = visible;
        if (visible)
            CustomSection.Visibility = Visibility.Visible;

        if (!animate || SpringScheduler.ShouldReduceMotion)
        {
            _customRevealOpacity.SnapTo(visible ? 1.0 : 0.0);
            _customRevealY.SnapTo(visible ? 0.0 : 12.0);
            CustomSection.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        if (visible)
        {
            if (CustomSection.Opacity < 0.05)
                _customRevealY.SnapTo(14.0);
            _customRevealOpacity.SetTarget(1.0);
            _customRevealY.SetTarget(0.0);
        }
        else
        {
            _customRevealOpacity.SetTarget(0.0);
            _customRevealY.SetTarget(10.0);
        }
    }

    private void UpdateResetButtonState(int low, int mid, int high, bool canControl)
    {
        bool isModified = low != CustomEqSettings.NeutralValue
            || mid != CustomEqSettings.NeutralValue
            || high != CustomEqSettings.NeutralValue;

        BtnReset.IsEnabled = canControl && isModified;
        TxtResetLabel.Foreground = (Brush)Application.Current.Resources[isModified ? "AccentBrush" : "TertiaryTextBrush"];
    }

    private async Task RefreshNowPlayingAsync()
    {
        if (!_isActive || _manager is null) return;

        var info = await _manager.GetNowPlayingAsync();
        var loc = Loc.Current;

        if (!info.HasActiveSession || string.IsNullOrWhiteSpace(info.Title))
        {
            _lastTrackKey = null;
            _lastThumbBytes = null;
            TxtMediaTitle.Text = loc.EqualizerNoMediaTitle;
            TxtMediaArtist.Text = loc.EqualizerNoMediaSubtitle;
            AlbumArtImage.Visibility = Visibility.Collapsed;
            FallbackMusicGlyph.Visibility = Visibility.Visible;
            SetPlayPauseGlyph(isPlaying: false);
            return;
        }

        string trackKey = $"{info.Title}|{info.Artist}";
        bool trackChanged = !string.Equals(_lastTrackKey, trackKey, StringComparison.Ordinal);
        _lastTrackKey = trackKey;

        TxtMediaTitle.Text = info.Title;
        TxtMediaArtist.Text = string.IsNullOrWhiteSpace(info.Artist) ? loc.EqualizerSyncedBadge : info.Artist;
        SetPlayPauseGlyph(info.IsPlaying);

        if (info.ThumbnailBytes is { Length: > 0 })
        {
            if (trackChanged || _lastThumbBytes is null || !_lastThumbBytes.SequenceEqual(info.ThumbnailBytes))
            {
                _lastThumbBytes = info.ThumbnailBytes;
                try
                {
                    using var ms = new MemoryStream(info.ThumbnailBytes);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    AlbumArtImage.Source = bmp;
                    AlbumArtImage.Visibility = Visibility.Visible;
                    FallbackMusicGlyph.Visibility = Visibility.Collapsed;
                }
                catch
                {
                    if (trackChanged)
                    {
                        AlbumArtImage.Visibility = Visibility.Collapsed;
                        FallbackMusicGlyph.Visibility = Visibility.Visible;
                    }
                }
            }
        }
        else if (trackChanged)
        {
            // Only clear artwork when switching to a genuinely different track that has no cover;
            // keep cached cover if SMTC transiently omitted the thumbnail for the same song.
            _lastThumbBytes = null;
            AlbumArtImage.Visibility = Visibility.Collapsed;
            FallbackMusicGlyph.Visibility = Visibility.Visible;
        }
    }

    private void SetPlayPauseGlyph(bool isPlaying)
    {
        MediaPlayPauseIcon.Data = (Geometry)Application.Current.Resources[isPlaying ? "IconPause" : "IconPlay"];
        MediaPlayPauseIcon.Margin = isPlaying ? new Thickness(0) : new Thickness(2, 0, 0, 0);
    }

    private void OnBackClick(object sender, RoutedEventArgs e) =>
        BackRequested?.Invoke(this, EventArgs.Empty);

    private async void OnRecommendedClick(object sender, MouseButtonEventArgs e)
    {
        if (_manager is null || !RowRecommended.IsEnabled) return;
        await _manager.SetCustomEqModeAsync(CustomEqMode.Recommended);
    }

    private async void OnCustomClick(object sender, MouseButtonEventArgs e)
    {
        if (_manager is null || !RowCustom.IsEnabled) return;
        await _manager.SetCustomEqModeAsync(CustomEqMode.Custom);
    }

    private async void OnGraphBandsChanged(object? sender, (int Low, int Mid, int High) bands)
    {
        if (_manager is null) return;
        UpdateResetButtonState(bands.Low, bands.Mid, bands.High, true);
        await _manager.SetCustomEqBandsAsync(bands.Low, bands.Mid, bands.High);
    }

    private async void OnResetClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        _manager.EqLibrary.PushUndo(_manager.CurrentState.CustomEq);
        EqGraph.SetBands(CustomEqSettings.NeutralValue, CustomEqSettings.NeutralValue, CustomEqSettings.NeutralValue, animate: true);
        UpdateResetButtonState(CustomEqSettings.NeutralValue, CustomEqSettings.NeutralValue, CustomEqSettings.NeutralValue, true);
        await _manager.ResetCustomEqAsync();
    }

    // ─────────────────────────── A11/A12: EQ Presets & Hold-to-Compare A/B ───────────────────────────

    private bool _eqPresetsLoading;

    private void RefreshEqPresetsUi(bool enabled, bool isEn)
    {
        if (_manager is null) return;
        _eqPresetsLoading = true;
        try
        {
            BtnSaveEqPreset.Content = isEn ? "Save" : "Сохранить";
            BtnUndoEq.Content = isEn ? "Undo" : "Отмена";
            BtnUndoEq.IsEnabled = enabled && _manager.EqLibrary.CanUndo;
            BtnSaveEqPreset.IsEnabled = enabled;
            BtnHoldCompareEq.IsEnabled = enabled;
            BtnHoldCompareEq.Content = isEn
                ? "Hold to Compare A/B (Recommended)"
                : "Удерживайте для сравнения A/B (Рекомендуемый)";

            var hwModel = _manager.CurrentState.HardwareModel != AirPodsModel.Unknown
                ? _manager.CurrentState.HardwareModel
                : _manager.CurrentState.ResolvedModel;
            var presets = _manager.EqLibrary.GetForModel(hwModel);
            ComboEqPreset.Items.Clear();
            foreach (var p in presets)
            {
                ComboEqPreset.Items.Add(new ComboBoxItem
                {
                    Tag = p.Id,
                    Content = $"{(p.IsFavorite ? "★ " : "")}{p.Name} ({p.Low}/{p.Mid}/{p.High})"
                });
            }
            ComboEqPreset.IsEnabled = enabled && ComboEqPreset.Items.Count > 0;
        }
        finally
        {
            _eqPresetsLoading = false;
        }
    }

    private async void OnEqPresetSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_eqPresetsLoading || _manager is null) return;
        if (ComboEqPreset.SelectedItem is ComboBoxItem item && item.Tag is string id)
        {
            await _manager.ApplyEqPresetByNameAsync(id);
        }
    }

    private void OnSaveEqPresetClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        var eq = _manager.CurrentState.CustomEq;
        string name = $"Custom {eq.Low}/{eq.Mid}/{eq.High}";
        _manager.SaveCurrentEqAsPreset(name);
        RefreshEqPresetsUi(true, Loc.Current.IsEn);
    }

    private async void OnUndoEqClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        await _manager.UndoLastEqChangeAsync();
        RefreshEqPresetsUi(true, Loc.Current.IsEn);
    }

    private async void OnCompareHoldDown(object sender, MouseButtonEventArgs e)
    {
        if (_manager is null) return;
        var baseline = _manager.EqCompare.BeginHoldCompare(_manager.CurrentState.CustomEq, CustomEqSettings.Default);
        if (baseline is not null)
        {
            BtnHoldCompareEq.CaptureMouse();
            await _manager.SetCustomEqAsync(baseline);
        }
    }

    private async void OnCompareHoldUp(object sender, MouseButtonEventArgs e) => await RestoreCompareIfHeldAsync();
    private async void OnCompareMouseLeave(object sender, MouseEventArgs e) { if (e.LeftButton != MouseButtonState.Pressed) await RestoreCompareIfHeldAsync(); }
    private async void OnCompareLostCapture(object sender, MouseEventArgs e) => await RestoreCompareIfHeldAsync();

    private async Task RestoreCompareIfHeldAsync()
    {
        if (_manager is null || !_manager.EqCompare.IsComparing) return;
        if (BtnHoldCompareEq.IsMouseCaptured) BtnHoldCompareEq.ReleaseMouseCapture();
        var restore = _manager.EqCompare.EndHoldCompare();
        if (restore is not null)
            await _manager.SetCustomEqAsync(restore);
    }

    private async void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        await _manager.ToggleNowPlayingAsync();
        await Task.Delay(180);
        await RefreshNowPlayingAsync();
    }
}

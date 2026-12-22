using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Aeris.App.DesignSystem;
using Aeris.App.Interop;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.Core.Models;
using Aeris.Core.Services;
using Aeris.Windows.Services;

namespace Aeris.App.Views;

public partial class WelcomeWindow : Window
{
    private const int TotalSteps = 4;
    private const double SegmentWidth = 92.0;

    private readonly AirPodsManager _manager;
    private readonly Action _onCompleted;
    private readonly bool _startFromOpenCase;
    private readonly string? _explicitFramesDir;
    private readonly CaseFrameSequencePlayer _casePlayer = new();

    private readonly SpringValue _backOpacity = new(0.0, 1.0, 0.20);
    private readonly SpringValue _themeSegmentX = new(0.0, 0.86, 0.24);
    private readonly SpringValue[] _dotWidths = new SpringValue[TotalSteps];
    private readonly SpringValue[] _featRowY = new SpringValue[4];
    private readonly SpringValue[] _featRowOpacity = new SpringValue[4];

    private readonly Border[] _dots;
    private readonly Grid[] _featRows;
    private readonly TranslateTransform[] _featTransforms;
    private readonly Stopwatch _ambientClock = Stopwatch.StartNew();

    private CaseAnimationSequenceSet? _sequenceSet;
    private ListeningMode[] _activeSlide1Modes =
    [
        ListeningMode.Off,
        ListeningMode.Transparency,
        ListeningMode.Adaptive,
        ListeningMode.NoiseCancellation
    ];

    private CancellationTokenSource? _transitionCts;
    private int _currentStep;
    private int _selectedModeIndex;
    private bool _isClosingAnimated;
    private bool _isUpdatingUi;
    private bool _ambientLoopHooked;
    private bool _hasAnimatedOrbs;
    private bool _hasInitializedThemePill;
    private bool _openCompletedAtFinalFrame;
    private bool _isTransitioningToReveal;
    private bool _revealTitleShown;
    private bool _hasShownSlide0Intro;
    private AirPodsModel _loadedVisualModel = AirPodsModel.Unknown;
    private AirPodsColor _loadedVisualColor = AirPodsColor.White;

    public WelcomeWindow(
        AirPodsManager manager,
        Action onCompleted,
        bool startFromOpenCase = false,
        string? explicitFramesDir = null)
    {
        InitializeComponent();
        _manager = manager;
        _onCompleted = onCompleted;
        _startFromOpenCase = startFromOpenCase;
        _explicitFramesDir = explicitFramesDir;

        _dots = [Dot0, Dot1, Dot2, Dot3];
        _featRows = [FeatRow0, FeatRow1, FeatRow2, FeatRow3];
        _featTransforms = [FeatRow0Y, FeatRow1Y, FeatRow2Y, FeatRow3Y];

        PreviewModeBar.SetAssetManager(_manager.AssetManager);
        PreviewModeBar.ModeClicked += async (_, mode) =>
        {
            _selectedModeIndex = Math.Max(0, Array.IndexOf(_activeSlide1Modes, mode));
            PreviewModeBar.Configure(_activeSlide1Modes, mode, isInteractive: true);
            UpdateActiveModeDescription(mode);
            if (_manager.CurrentState.IsConnected && _manager.CurrentState.IsAdvancedControlAvailable)
            {
                await _manager.SetListeningModeAsync(mode);
            }
        };

        SetupSprings();
        LoadStaticIconsAndResolveVisual();

        SpringInteraction.AttachPressScale(BtnNext, 0.96);
        SpringInteraction.AttachPressScale(BtnBack, 0.96);
        SpringInteraction.AttachPressScale(BtnLangToggle, 0.94);
        SpringInteraction.AttachPressScale(BtnSkip, 0.94);
        SpringInteraction.AttachPressScale(BtnClose, 0.90);

        _manager.StateChanged += OnManagerStateChanged;
        SourceInitialized += (_, _) => ApplyThemeAndBackdrop();
        Loaded += (_, _) => OnWindowLoaded();
        Closed += (_, _) =>
        {
            _manager.StateChanged -= OnManagerStateChanged;
            WindowBackdropHelper.ClearBackdropCache(this);
            CleanupHooks();
        };
    }

    private void OnWindowLoaded()
    {
        ApplyThemeAndBackdrop();
        RefreshLocalizedText();
        SyncQuickPreferenceToggles();
        ConfigureSlide1ModesForCurrentDevice();

        // Hide Slide 0 text + Start button briefly so frame 000 is visible first, then fade in at 240 ms
        if (!SpringScheduler.ShouldReduceMotion && _sequenceSet is not null)
        {
            Slide0.Opacity = 0;
            BtnNext.Opacity = 0;
            Slide0Y.Y = 8;
        }
        else
        {
            Slide0.Opacity = 1;
            BtnNext.Opacity = 1;
            Slide0Y.Y = 0;
            _hasShownSlide0Intro = true;
        }

        StartInitialCaseVisual();
        UpdateAmbientLoopState();
    }

    private void StartInitialCaseVisual()
    {
        if (_sequenceSet is not null)
        {
            CaseShadow.Opacity = 0.65;
            WelcomeHeroImage.Opacity = 1.0;
            WelcomeHeroCrossfadeImage.Opacity = 0.0;
            WelcomeHeroCrossfadeImage.Source = null;

            int staticOpenFrame = Math.Min(CaseAnimationResolver.DefaultOpenStaticFrame, _sequenceSet.OpenFrameCount - 1);
            int lastOpenFrame = _sequenceSet.OpenFrameCount - 1;

            if (SpringScheduler.ShouldReduceMotion)
            {
                _casePlayer.ShowStaticFrame(WelcomeHeroImage, _sequenceSet.OpenDirectory, staticOpenFrame);
                _openCompletedAtFinalFrame = false;
                Slide0.Opacity = 1;
                BtnNext.Opacity = 1;
                _hasShownSlide0Intro = true;
                return;
            }

            // If launched directly from Setup (which already played Open/000..077),
            // start from the open case (frame 077) and continue the rotation instead of repeating lid open twice!
            int startFrame = _startFromOpenCase ? staticOpenFrame : 0;
            _openCompletedAtFinalFrame = false;

            bool started = _casePlayer.Play(
                WelcomeHeroImage,
                _sequenceSet.OpenDirectory,
                startFrame,
                lastOpenFrame,
                fps: 60.0,
                showFirstFrameImmediately: true,
                onFrameShown: null,
                onCompleted: () =>
                {
                    _openCompletedAtFinalFrame = true;
                });

            if (started)
            {
                ScheduleSlide0IntroReveal();
                return;
            }
        }

        // Fallback: real hero.png for the resolved model with calm fade-in (no float, no bounce)
        ShowStaticModelHero(fadeIn: !SpringScheduler.ShouldReduceMotion);
        Slide0.Opacity = 1;
        BtnNext.Opacity = 1;
        Slide0Y.Y = 0;
        _hasShownSlide0Intro = true;
    }

    private void ScheduleSlide0IntroReveal()
    {
        if (_hasShownSlide0Intro) return;
        _hasShownSlide0Intro = true;

        var cts = ResetTransitionCts();
        var ct = cts.Token;
        _ = Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                await Task.Delay(240, ct);
                if (ct.IsCancellationRequested || _currentStep != 0 || _isTransitioningToReveal)
                    return;

                AnimateOpacity(Slide0, 0.0, 1.0, 320);
                AnimateOpacity(BtnNext, 0.0, 1.0, 320);
                AnimateTranslateY(Slide0Y, 8.0, 0.0, 340);
            }
            catch (TaskCanceledException) { }
        });
    }

    private void LoadStaticIconsAndResolveVisual()
    {
        string? iconPng = _manager.AssetManager.GetAppIconPngPath();
        if (!string.IsNullOrEmpty(iconPng) && File.Exists(iconPng))
        {
            var iconBmp = LoadBitmap(iconPng, 256);
            TopAppIcon.Source = iconBmp;
            ReadyAppIcon.Source = iconBmp;
        }

        ResolveVisualSourceForState(_manager.CurrentState);
    }

    private void ResolveVisualSourceForState(AirPodsDeviceState state)
    {
        bool isDeviceKnown = state.IsPaired || state.IsConnected || state.ResolvedModel != AirPodsModel.Unknown;
        _loadedVisualModel = state.ResolvedModel;
        _loadedVisualColor = state.DetectedColor;

        var searchRoots = CaseAnimationResolver.BuildDefaultSearchRoots(
            explicitFramesDir: _explicitFramesDir);

        // User note: use Open/Reveal animation for unknown pre-detection state AND all AirPods Pro generations (Pro 1/2/3).
        // Non-Pro known models (AirPods 1-5, Max) only animate if a matching model folder exists; otherwise show real hero.png.
        _sequenceSet = CaseAnimationResolver.TryResolve(
            state.ResolvedModel,
            state.DetectedColor,
            isDeviceKnown,
            searchRoots,
            requireReveal: false);

        if (_sequenceSet is not null)
        {
            int initialFrame = (_startFromOpenCase || SpringScheduler.ShouldReduceMotion)
                ? Math.Min(CaseAnimationResolver.DefaultOpenStaticFrame, _sequenceSet.OpenFrameCount - 1)
                : 0;
            var firstBmp = CaseFrameSequencePlayer.TryLoadFrameSync(_sequenceSet.GetOpenFramePath(initialFrame));
            if (firstBmp is not null)
            {
                WelcomeHeroImage.Source = firstBmp;
                return;
            }

            // Missing/corrupted frame 0 — gracefully fall back without animation
            _sequenceSet = null;
        }

        ShowStaticModelHero(fadeIn: false);
    }

    private void ShowStaticModelHero(bool fadeIn)
    {
        _casePlayer.Stop();
        var state = _manager.CurrentState;
        bool isKnown = state.IsPaired || state.IsConnected || state.ResolvedModel != AirPodsModel.Unknown;
        string? heroPath = isKnown
            ? _manager.AssetManager.GetHeroImagePath(state.ResolvedModel, state.DetectedColor)
            : _manager.AssetManager.GetAppIconPngPath();

        if (!string.IsNullOrEmpty(heroPath) && File.Exists(heroPath))
        {
            WelcomeHeroImage.Source = LoadBitmap(heroPath, 512);
            CaseShadow.Opacity = isKnown ? 0.55 : 0.0;
            if (fadeIn)
                AnimateOpacity(WelcomeHeroImage, 0.0, 1.0, 260);
            else
                WelcomeHeroImage.Opacity = 1.0;
        }
    }

    private void OnManagerStateChanged(object? sender, AirPodsDeviceState state)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosingAnimated) return;

            bool modelChanged = state.ResolvedModel != _loadedVisualModel || state.DetectedColor != _loadedVisualColor;
            if (modelChanged && _currentStep == 0 && !_isTransitioningToReveal && !_casePlayer.IsPlaying)
            {
                ResolveVisualSourceForState(state);
            }

            ConfigureSlide1ModesForCurrentDevice();
        });
    }

    private void ConfigureSlide1ModesForCurrentDevice()
    {
        var state = _manager.CurrentState;
        var loc = Loc.Current;
        bool isKnown = state.IsPaired || state.IsConnected || state.ResolvedModel != AirPodsModel.Unknown;
        bool isLiveControl = state.IsConnected && state.IsAdvancedControlAvailable;

        if (isLiveControl)
        {
            ModeSourceDot.Fill = (Brush)Application.Current.Resources["BatteryGreenBrush"];
            TxtModeSourceBadge.Text = loc.WelcomeModeLiveBadge(state.FriendlyName);
        }
        else
        {
            ModeSourceDot.Fill = (Brush)Application.Current.Resources["TertiaryTextBrush"];
            TxtModeSourceBadge.Text = loc.WelcomeModePreviewBadge;
        }

        if (isKnown)
        {
            var caps = DeviceCapabilitiesService.GetCapabilities(state.ResolvedModel);
            var modes = new List<ListeningMode>(4);
            if (_manager.Settings.AllowOffModeInBar && caps.SupportsNoiseCancellation)
                modes.Add(ListeningMode.Off);
            if (caps.SupportsTransparency)
                modes.Add(ListeningMode.Transparency);
            if (caps.SupportsAdaptive)
                modes.Add(ListeningMode.Adaptive);
            if (caps.SupportsNoiseCancellation)
                modes.Add(ListeningMode.NoiseCancellation);

            if (modes.Count == 0)
            {
                ModeBarCard.Visibility = Visibility.Collapsed;
                NoModesCard.Visibility = Visibility.Visible;
                TxtNoModesNotice.Text = loc.WelcomeNoModesNotice(AirPodsModelCatalog.GetInfo(state.ResolvedModel).DisplayName);
                return;
            }

            ModeBarCard.Visibility = Visibility.Visible;
            NoModesCard.Visibility = Visibility.Collapsed;
            _activeSlide1Modes = modes.ToArray();
        }
        else
        {
            ModeBarCard.Visibility = Visibility.Visible;
            NoModesCard.Visibility = Visibility.Collapsed;
            _activeSlide1Modes =
            [
                ListeningMode.Off,
                ListeningMode.Transparency,
                ListeningMode.Adaptive,
                ListeningMode.NoiseCancellation
            ];
        }

        ListeningMode activeMode = isLiveControl && state.EffectiveListeningMode.HasValue && _activeSlide1Modes.Contains(state.EffectiveListeningMode.Value)
            ? state.EffectiveListeningMode.Value
            : _activeSlide1Modes[Math.Clamp(_selectedModeIndex, 0, _activeSlide1Modes.Length - 1)];

        _selectedModeIndex = Math.Max(0, Array.IndexOf(_activeSlide1Modes, activeMode));
        PreviewModeBar.Configure(_activeSlide1Modes, activeMode, isInteractive: true);
        UpdateActiveModeDescription(activeMode);
    }

    private void SetupSprings()
    {
        _backOpacity.Updated = (v, _) =>
        {
            double clamped = Math.Clamp(v, 0, 1);
            BtnBack.Opacity = clamped;
            BtnBack.IsHitTestVisible = clamped > 0.25;
        };

        _themeSegmentX.Updated = (x, _) => ThemeSegmentX.X = x;

        for (int i = 0; i < TotalSteps; i++)
        {
            int idx = i;
            _dotWidths[i] = new SpringValue(i == 0 ? 22.0 : 6.0, 0.80, 0.26)
            {
                Updated = (w, _) => _dots[idx].Width = Math.Max(6.0, w)
            };
        }

        for (int i = 0; i < 4; i++)
        {
            int idx = i;
            _featRowY[i] = new SpringValue(0, 0.86, 0.34)
            {
                Updated = (y, _) => _featTransforms[idx].Y = y
            };
            _featRowOpacity[i] = new SpringValue(1, 1.0, 0.26)
            {
                Updated = (o, _) => _featRows[idx].Opacity = Math.Clamp(o, 0, 1)
            };
        }
    }

    private static BitmapImage LoadBitmap(string path, int decodeWidth)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = fs;
        bmp.DecodePixelWidth = decodeWidth;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void ApplyThemeAndBackdrop()
    {
        bool isDark = ThemeService.ResolveIsDark(_manager.Settings.Theme);
        bool isClear = ThemeService.ResolveGlassLookIsClear(_manager.Settings.GlassLook);
        bool useAcrylic = _manager.Settings.EnableTransparency && SystemAppearanceReader.IsSystemTransparencyEnabled();
        SpringScheduler.ReduceMotionOverride = _manager.Settings.ReduceMotion;

        ThemeService.Apply(
            _manager.Settings.Theme,
            _manager.Settings.EnableTransparency,
            _manager.Settings.GlassOpacity,
            _manager.Settings.BackgroundTintHex,
            _manager.Settings.AccentColorHex,
            _manager.Settings.BackgroundStyle,
            _manager.Settings.GlassLook);
        WindowBackdropHelper.ApplyWindows11Acrylic(this, isDark, useAcrylic, isClear, _manager.Settings.GlassOpacity);

        string activeStyle = (_manager.Settings.BackgroundStyle ?? ThemeService.StyleObsidian).Trim();
        bool isObsidian = string.Equals(activeStyle, ThemeService.StyleObsidian, StringComparison.OrdinalIgnoreCase);

        // Calm studio gradient per spec (#24262B -> #111215, text #F7FAFF in Dark; clean edge-defining cool gray in Light)
        if (isObsidian && !useAcrylic)
        {
            var studioBg = isDark
                ? new LinearGradientBrush(Color.FromRgb(0x24, 0x26, 0x2B), Color.FromRgb(0x11, 0x12, 0x15), new Point(0.5, 0), new Point(0.5, 1))
                : new LinearGradientBrush(Color.FromRgb(0xEA, 0xED, 0xF2), Color.FromRgb(0xDC, 0xE1, 0xE9), new Point(0.5, 0), new Point(0.5, 1));
            studioBg.Freeze();
            WindowSurface.Background = studioBg;

            var primaryBrush = new SolidColorBrush(isDark ? Color.FromRgb(0xF7, 0xFA, 0xFF) : Color.FromRgb(0x14, 0x15, 0x19));
            primaryBrush.Freeze();
            TxtStep1Title.Foreground = primaryBrush;
            TxtStep2Title.Foreground = primaryBrush;
            TxtBrandName.Foreground = primaryBrush;
        }
        else
        {
            WindowSurface.SetResourceReference(Border.BackgroundProperty, "WindowTintBrush");
            TxtStep1Title.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            TxtStep2Title.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            TxtBrandName.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
        }

        // Keep white plastic case edges distinct in Light theme with a softer shadow
        CaseShadow.Fill = CreateCaseShadowBrush(isDark);

        var palette = ThemeService.GetAuraPalette(
            _manager.Settings.BackgroundStyle,
            _manager.Settings.AccentColorHex,
            isDark);

        _hasAnimatedOrbs = palette.ShowOrbs;
        if (palette.ShowOrbs)
        {
            AmbientCanvas.Visibility = Visibility.Visible;
            OrbPrimary.Fill = CreateWelcomeOrbBrush(palette.Orb1, isDark ? (byte)0x5C : (byte)0x26);
            OrbSecondary.Fill = CreateWelcomeOrbBrush(palette.Orb2, isDark ? (byte)0x48 : (byte)0x1E);
            OrbPrimary.Opacity = isDark ? 0.42 : 0.24;
            OrbSecondary.Opacity = isDark ? 0.30 : 0.18;
        }
        else
        {
            AmbientCanvas.Visibility = Visibility.Collapsed;
        }

        StudioSpotlight.Opacity = isDark ? (useAcrylic ? 0.08 : 0.16) : 0.10;

        bool isPureGlass = string.Equals(activeStyle, ThemeService.StylePureGlass, StringComparison.OrdinalIgnoreCase);
        WelcomeGlassLookRow.Visibility = isPureGlass ? Visibility.Visible : Visibility.Collapsed;

        PreviewModeBar.RefreshTheme();
        UpdateDotBrushes();
        UpdateQuickSelectorHighlights(snapThemePill: !_hasInitializedThemePill);
        _hasInitializedThemePill = true;
        RebuildWelcomeStylePicker();
        UpdateAmbientLoopState();
    }

    private static RadialGradientBrush CreateCaseShadowBrush(bool isDark)
    {
        var brush = new RadialGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(isDark ? (byte)0x54 : (byte)0x2E, 0, 0, 0), 0.0),
            new(Color.FromArgb(isDark ? (byte)0x1E : (byte)0x12, 0, 0, 0), 0.56),
            new(Color.FromArgb(0x00, 0, 0, 0), 1.0)
        });
        brush.Freeze();
        return brush;
    }

    private static RadialGradientBrush CreateWelcomeOrbBrush(Color color, byte centerAlpha)
    {
        var brush = new RadialGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(centerAlpha, color.R, color.G, color.B), 0.0),
            new(Color.FromArgb((byte)(centerAlpha / 3), color.R, color.G, color.B), 0.52),
            new(Color.FromArgb(0x00, color.R, color.G, color.B), 1.0)
        });
        brush.Freeze();
        return brush;
    }

    private void RebuildWelcomeStylePicker()
    {
        if (WelcomeBgStyleGrid is null) return;
        WelcomeBgStyleGrid.Children.Clear();

        var s = _manager.Settings;
        var loc = Loc.Current;
        bool isDark = ThemeService.ResolveIsDark(s.Theme);
        string activeStyle = string.IsNullOrWhiteSpace(s.BackgroundStyle)
            ? ThemeService.StyleObsidian
            : s.BackgroundStyle.Trim().ToLowerInvariant();
        string curAccent = string.IsNullOrWhiteSpace(s.AccentColorHex) ? "#0A84FF" : s.AccentColorHex;
        Color accentCol = ThemeService.TryParseHexColor(curAccent, out Color ac) ? ac : Color.FromRgb(0x0A, 0x84, 0xFF);

        foreach (var preset in StyleView.BackgroundStylePresets)
        {
            bool selected = string.Equals(activeStyle, preset.Key, StringComparison.OrdinalIgnoreCase);
            var palette = ThemeService.GetAuraPalette(preset.Key, curAccent, isDark);
            var card = StyleView.CreateGalleryCard(
                preset.Key,
                palette,
                accentCol,
                isDark,
                preset.Label(loc),
                selected,
                () =>
                {
                    _manager.Settings.BackgroundStyle = preset.Key;
                    _manager.Settings.BackgroundTintHex = string.Empty;
                    bool pickedGlass = string.Equals(preset.Key, ThemeService.StylePureGlass, StringComparison.OrdinalIgnoreCase);
                    _manager.Settings.EnableTransparency = pickedGlass;
                    _manager.SaveSettings();
                    ApplyThemeAndBackdrop();
                },
                cardHeight: 36);
            card.Margin = new Thickness(3.5, 2.5, 3.5, 2.5);
            WelcomeBgStyleGrid.Children.Add(card);
        }
    }

    private void AnimateExitAndFinish()
    {
        if (_isClosingAnimated) return;
        _isClosingAnimated = true;

        _manager.Settings.HasCompletedOnboarding = true;
        _manager.SaveSettings();
        CleanupHooks();

        Close();
        _onCompleted();
    }

    private void UpdateAmbientLoopState()
    {
        // Only run CompositionTarget.Rendering for optional user-selected aura orbs;
        // NEVER animate WelcomeHeroImage float or breath!
        bool shouldRun = !_isClosingAnimated &&
                         !SpringScheduler.ShouldReduceMotion &&
                         _hasAnimatedOrbs &&
                         WindowState != WindowState.Minimized;
        if (shouldRun && !_ambientLoopHooked)
        {
            _ambientLoopHooked = true;
            CompositionTarget.Rendering += OnAmbientRendering;
        }
        else if (!shouldRun && _ambientLoopHooked)
        {
            _ambientLoopHooked = false;
            CompositionTarget.Rendering -= OnAmbientRendering;
        }
    }

    private void CleanupHooks()
    {
        CancelTransitionCts();
        _casePlayer.Dispose();
        if (_ambientLoopHooked)
        {
            _ambientLoopHooked = false;
            CompositionTarget.Rendering -= OnAmbientRendering;
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            _casePlayer.Pause();
            UpdateAmbientLoopState();
        }
        else
        {
            _casePlayer.Resume();
            UpdateAmbientLoopState();
        }
    }

    private void OnAmbientRendering(object? sender, EventArgs e)
    {
        if (SpringScheduler.ShouldReduceMotion || !_hasAnimatedOrbs) return;

        double t = _ambientClock.Elapsed.TotalSeconds;
        OrbPrimaryMove.X = Math.Sin(t * 0.45) * 34.0;
        OrbPrimaryMove.Y = Math.Cos(t * 0.35) * 18.0;
        OrbSecondaryMove.X = Math.Cos(t * 0.40) * 28.0;
        OrbSecondaryMove.Y = Math.Sin(t * 0.50) * 20.0;
    }

    private CancellationTokenSource ResetTransitionCts()
    {
        CancelTransitionCts();
        _transitionCts = new CancellationTokenSource();
        return _transitionCts;
    }

    private void CancelTransitionCts()
    {
        var old = _transitionCts;
        _transitionCts = null;
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
            old.Dispose();
        }
    }

    public void JumpToStep(int step) => GoToStep(step);

    private void GoToStep(int targetStep)
    {
        int clamped = Math.Clamp(targetStep, 0, TotalSteps - 1);
        if (clamped == _currentStep && !_isTransitioningToReveal)
            return;

        // Guard against duplicate clicks launching a second Reveal animation
        if (_isTransitioningToReveal && clamped == 1)
            return;

        int previousStep = _currentStep;
        _currentStep = clamped;
        _isTransitioningToReveal = false;
        CancelTransitionCts();

        RefreshNavControls();
        UpdateStepIndicators();
        UpdateDotBrushes();
        UpdateAmbientLoopState();

        // Ensure Start/Next button is visible on any step navigation
        BtnNext.BeginAnimation(OpacityProperty, null);
        BtnNext.Opacity = 1.0;

        if (previousStep == 0 && clamped == 1)
        {
            TransitionSlide0ToSlide1();
            return;
        }

        // Direct step transitions (Back, Dots, Slide 1->2, Slide 2->3, etc.)
        _casePlayer.Stop();
        WelcomeHeroCrossfadeImage.BeginAnimation(OpacityProperty, null);
        WelcomeHeroCrossfadeImage.Opacity = 0.0;
        WelcomeHeroCrossfadeImage.Source = null;
        WelcomeHeroImage.BeginAnimation(OpacityProperty, null);
        WelcomeHeroImage.Opacity = 1.0;

        bool showCaseStage = clamped is 0 or 1;
        CaseStageHost.Visibility = showCaseStage ? Visibility.Visible : Visibility.Collapsed;
        CaseStageHost.Opacity = showCaseStage ? 1.0 : 0.0;

        if (clamped == 0)
        {
            if (_sequenceSet is not null)
            {
                int restFrame = _openCompletedAtFinalFrame
                    ? _sequenceSet.OpenFrameCount - 1
                    : Math.Min(CaseAnimationResolver.DefaultOpenStaticFrame, _sequenceSet.OpenFrameCount - 1);
                _casePlayer.ShowStaticFrame(WelcomeHeroImage, _sequenceSet.OpenDirectory, restFrame);
                _openCompletedAtFinalFrame = restFrame == _sequenceSet.OpenFrameCount - 1;
                CaseShadow.Opacity = 0.65;
            }
            ShowExclusiveSlide(Slide0);
            Slide0Y.Y = 0;
        }
        else if (clamped == 1)
        {
            ConfigureSlide1ModesForCurrentDevice();
            if (_sequenceSet is { HasReveal: true })
            {
                int lastReveal = _sequenceSet.RevealFrameCount - 1;
                _casePlayer.ShowStaticFrame(WelcomeHeroImage, _sequenceSet.RevealDirectory!, lastReveal);
                CaseShadow.Opacity = 0.0;
            }
            ShowExclusiveSlide(Slide1);
            Slide1Y.Y = 0;
        }
        else if (clamped == 2)
        {
            ShowExclusiveSlide(Slide2);
            if (!SpringScheduler.ShouldReduceMotion)
                TriggerFeatureRowsStagger();
        }
        else
        {
            ShowExclusiveSlide(Slide3);
        }
    }

    private void TransitionSlide0ToSlide1()
    {
        ConfigureSlide1ModesForCurrentDevice();

        // No Reveal frames or Reduce Motion -> calm direct transition
        if (_sequenceSet is not { HasReveal: true } || SpringScheduler.ShouldReduceMotion)
        {
            _casePlayer.Stop();
            CaseStageHost.Visibility = Visibility.Visible;
            CaseStageHost.Opacity = 1.0;

            if (_sequenceSet is { HasReveal: true })
            {
                int lastReveal = _sequenceSet.RevealFrameCount - 1;
                _casePlayer.ShowStaticFrame(WelcomeHeroImage, _sequenceSet.RevealDirectory!, lastReveal);
                CaseShadow.Opacity = 0.0;
            }

            ShowExclusiveSlide(Slide1);
            Slide1Y.Y = 0;
            return;
        }

        _isTransitioningToReveal = true;
        _revealTitleShown = false;
        var cts = ResetTransitionCts();
        var ct = cts.Token;

        // 1. Hide Slide 0 title & controls BEFORE the case begins moving downward
        Slide0.IsHitTestVisible = false;
        Slide1.Visibility = Visibility.Visible;
        Slide1.Opacity = 0;
        Slide1.IsHitTestVisible = false;
        Slide1Y.Y = 10;
        Slide2.Visibility = Visibility.Collapsed;
        Slide3.Visibility = Visibility.Collapsed;

        AnimateOpacity(Slide0, Slide0.Opacity, 0.0, 110);

        bool atNaturalSeam = _openCompletedAtFinalFrame && !_casePlayer.IsPlaying;
        string revealDir = _sequenceSet.RevealDirectory!;
        int lastRevealFrame = _sequenceSet.RevealFrameCount - 1;
        int titleRevealFrame = Math.Min(CaseAnimationResolver.DefaultRevealTitleFrame, lastRevealFrame);

        _ = Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                // Let Slide 0 title disappear cleanly before the case drops down
                await Task.Delay(115, ct);
                if (ct.IsCancellationRequested || _currentStep != 1) return;
                Slide0.Visibility = Visibility.Collapsed;

                if (atNaturalSeam)
                {
                    // Natural seam Open/379 -> Reveal/000: switch directly!
                    StartRevealSequence(revealDir, lastRevealFrame, titleRevealFrame);
                }
                else
                {
                    // Early user click: crossfade current Open frame -> Reveal/000 over 140 ms (120-160 ms spec)
                    _casePlayer.Stop();
                    var revealZero = CaseFrameSequencePlayer.TryLoadFrameSync(_sequenceSet.GetRevealFramePath(0));
                    if (revealZero is null)
                    {
                        _isTransitioningToReveal = false;
                        RevealSlide1ContentNow();
                        return;
                    }

                    WelcomeHeroCrossfadeImage.Source = revealZero;
                    WelcomeHeroCrossfadeImage.Opacity = 0.0;
                    AnimateOpacity(WelcomeHeroImage, 1.0, 0.0, 140);
                    AnimateOpacity(WelcomeHeroCrossfadeImage, 0.0, 1.0, 140);

                    await Task.Delay(145, ct);
                    if (ct.IsCancellationRequested || _currentStep != 1) return;

                    WelcomeHeroImage.BeginAnimation(OpacityProperty, null);
                    WelcomeHeroCrossfadeImage.BeginAnimation(OpacityProperty, null);
                    WelcomeHeroImage.Source = revealZero;
                    WelcomeHeroImage.Opacity = 1.0;
                    WelcomeHeroCrossfadeImage.Opacity = 0.0;
                    WelcomeHeroCrossfadeImage.Source = null;

                    StartRevealSequence(revealDir, lastRevealFrame, titleRevealFrame, alreadyShowingZero: true);
                }
            }
            catch (TaskCanceledException) { }
        });
    }

    private void StartRevealSequence(string revealDir, int lastRevealFrame, int titleRevealFrame, bool alreadyShowingZero = false)
    {
        // Fade out grounded case shadow as the case drops below the bottom of the stage
        AnimateOpacity(CaseShadow, CaseShadow.Opacity, 0.0, 320);

        bool started = _casePlayer.Play(
            WelcomeHeroImage,
            revealDir,
            startFrame: 0,
            endFrame: lastRevealFrame,
            fps: 60.0,
            showFirstFrameImmediately: !alreadyShowingZero,
            onFrameShown: frame =>
            {
                if (!_revealTitleShown && frame >= titleRevealFrame && _currentStep == 1)
                {
                    _revealTitleShown = true;
                    RevealSlide1ContentNow();
                }
            },
            onCompleted: () =>
            {
                _isTransitioningToReveal = false;
                if (!_revealTitleShown && _currentStep == 1)
                {
                    _revealTitleShown = true;
                    RevealSlide1ContentNow();
                }
            });

        if (!started)
        {
            _isTransitioningToReveal = false;
            RevealSlide1ContentNow();
        }
    }

    private void RevealSlide1ContentNow()
    {
        Slide1.Visibility = Visibility.Visible;
        Slide1.IsHitTestVisible = true;
        if (SpringScheduler.ShouldReduceMotion)
        {
            Slide1.Opacity = 1.0;
            Slide1Y.Y = 0.0;
        }
        else
        {
            AnimateOpacity(Slide1, 0.0, 1.0, 280);
            AnimateTranslateY(Slide1Y, 10.0, 0.0, 300);
        }
    }

    private void ShowExclusiveSlide(Grid active)
    {
        Grid[] all = [Slide0, Slide1, Slide2, Slide3];
        foreach (var g in all)
        {
            bool isTarget = ReferenceEquals(g, active);
            g.BeginAnimation(OpacityProperty, null);
            g.Visibility = isTarget ? Visibility.Visible : Visibility.Collapsed;
            g.IsHitTestVisible = isTarget;
            if (isTarget)
            {
                if (SpringScheduler.ShouldReduceMotion)
                    g.Opacity = 1.0;
                else
                    AnimateOpacity(g, 0.0, 1.0, 220);
            }
            else
            {
                g.Opacity = 0.0;
            }
        }
    }

    private void UpdateStepIndicators()
    {
        if (SpringScheduler.ShouldReduceMotion)
        {
            _backOpacity.SnapTo(_currentStep > 0 ? 1.0 : 0.0);
            for (int i = 0; i < TotalSteps; i++)
                _dotWidths[i].SnapTo(i == _currentStep ? 22.0 : 6.0);
        }
        else
        {
            _backOpacity.SetTarget(_currentStep > 0 ? 1.0 : 0.0);
            for (int i = 0; i < TotalSteps; i++)
                _dotWidths[i].SetTarget(i == _currentStep ? 22.0 : 6.0);
        }
    }

    private static void AnimateOpacity(UIElement target, double from, double to, int durationMs)
    {
        var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        target.BeginAnimation(OpacityProperty, anim);
    }

    private static void AnimateTranslateY(TranslateTransform target, double from, double to, int durationMs)
    {
        var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        target.BeginAnimation(TranslateTransform.YProperty, anim);
    }

    private void TriggerFeatureRowsStagger()
    {
        for (int i = 0; i < 4; i++)
        {
            _featRowY[i].SnapTo(16.0 + i * 5.0);
            _featRowOpacity[i].SnapTo(0.0);
        }

        Dispatcher.BeginInvoke(async () =>
        {
            for (int i = 0; i < 4; i++)
            {
                if (_currentStep != 2) return;
                _featRowY[i].SetTarget(0.0);
                _featRowOpacity[i].SetTarget(1.0);
                await Task.Delay(50);
            }
        });
    }

    private void UpdateActiveModeDescription(ListeningMode mode)
    {
        var loc = Loc.Current;
        TxtActiveModeDesc.Text = mode switch
        {
            ListeningMode.Off => loc.WelcomeModeDescOff,
            ListeningMode.Transparency => loc.WelcomeModeDescTransparency,
            ListeningMode.Adaptive => loc.WelcomeModeDescAdaptive,
            ListeningMode.NoiseCancellation => loc.WelcomeModeDescAnc,
            _ => loc.WelcomeModeDescAnc
        };
    }

    private void UpdateDotBrushes()
    {
        var activeBrush = (Brush)Application.Current.Resources["AccentBrush"];
        var inactiveBrush = (Brush)Application.Current.Resources["RingTrackBrush"];
        for (int i = 0; i < TotalSteps; i++)
        {
            _dots[i].Background = i == _currentStep ? activeBrush : inactiveBrush;
        }
    }

    private void RefreshNavControls()
    {
        var loc = Loc.Current;
        BtnBack.Content = loc.Back;
        BtnSkip.Content = loc.WelcomeSkip;
        BtnNext.Content = _currentStep switch
        {
            0 => loc.WelcomeBegin,
            TotalSteps - 1 => loc.WelcomeStart,
            _ => loc.WelcomeNext
        };
    }

    private void RefreshLocalizedText()
    {
        var loc = Loc.Current;
        loc.Language = _manager.Settings.Language;

        Title = $"Aeris — {loc.WelcomeStep1Title}";
        TxtLangCode.Text = _manager.Settings.Language == "en" ? "EN" : "RU";

        TxtStep1Title.Text = loc.WelcomeStep1Title;
        TxtStep1Body.Text = loc.WelcomeStep1Body;

        BtnThemeSys.Content = loc.ThemeSystem;
        BtnThemeDark.Content = loc.ThemeDark;
        BtnThemeLight.Content = loc.ThemeLight;
        BtnGlassClear.Content = loc.GlassLookClear;
        BtnGlassTinted.Content = loc.GlassLookTinted;

        TxtStep2Title.Text = loc.WelcomeStep2Title;
        TxtStep2Hint.Text = loc.WelcomeStep2InteractiveHint;

        TxtStep3Title.Text = loc.WelcomeStep3Title;
        TxtStep3Body.Text = loc.WelcomeStep3Body;
        TxtFeatEqTitle.Text = loc.WelcomeFeatEqTitle;
        TxtFeatEqDesc.Text = loc.WelcomeFeatEqDesc;
        TxtFeat1Title.Text = loc.WelcomeFeat1Title;
        TxtFeat1Desc.Text = loc.WelcomeFeat1Desc;
        TxtFeat2Title.Text = loc.WelcomeFeat2Title;
        TxtFeat2Desc.Text = loc.WelcomeFeat2Desc;
        TxtFeat3Title.Text = loc.WelcomeFeat3Title;
        TxtFeat3Desc.Text = loc.WelcomeFeat3Desc;

        TxtStep4Title.Text = loc.WelcomeStep4Title;
        TxtStep4Body.Text = loc.WelcomeStep4Body;
        LblQuickAutoStart.Text = loc.LaunchWithWindows;
        LblQuickStartMin.Text = loc.StartMinimized;
        LblQuickPopup.Text = loc.ConnectionPopupLabel;

        ConfigureSlide1ModesForCurrentDevice();
        PreviewModeBar.RefreshLocalization();
        RefreshNavControls();
        UpdateQuickSelectorHighlights(snapThemePill: true);
        RebuildWelcomeStylePicker();
    }

    private void SyncQuickPreferenceToggles()
    {
        _isUpdatingUi = true;
        try
        {
            ToggleQuickAutoStart.IsChecked = _manager.Settings.AutoStart;
            ToggleQuickStartMin.IsChecked = _manager.Settings.StartMinimized;
            ToggleQuickPopup.IsChecked = _manager.Settings.ShowConnectionPopup;
        }
        finally
        {
            _isUpdatingUi = false;
        }
    }

    private void UpdateQuickSelectorHighlights(bool snapThemePill = false)
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var secondary = (Brush)Application.Current.Resources["SecondaryTextBrush"];

        int idx = _manager.Settings.Theme switch
        {
            AppThemePreference.System => 0,
            AppThemePreference.Dark => 1,
            _ => 2
        };

        double targetX = idx * SegmentWidth;
        if (snapThemePill || SpringScheduler.ShouldReduceMotion)
            _themeSegmentX.SnapTo(targetX);
        else
            _themeSegmentX.SetTarget(targetX);

        void StyleSeg(Button btn, bool active)
        {
            btn.Foreground = active ? Brushes.White : secondary;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
        }

        StyleSeg(BtnThemeSys, idx == 0);
        StyleSeg(BtnThemeDark, idx == 1);
        StyleSeg(BtnThemeLight, idx == 2);

        bool isClear = ThemeService.ResolveGlassLookIsClear(_manager.Settings.GlassLook);
        BtnGlassClear.Background = isClear ? accent : Brushes.Transparent;
        BtnGlassClear.Foreground = isClear ? Brushes.White : secondary;
        BtnGlassClear.FontWeight = isClear ? FontWeights.SemiBold : FontWeights.Medium;

        BtnGlassTinted.Background = !isClear ? accent : Brushes.Transparent;
        BtnGlassTinted.Foreground = !isClear ? Brushes.White : secondary;
        BtnGlassTinted.FontWeight = !isClear ? FontWeights.SemiBold : FontWeights.Medium;
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnLangToggleClick(object sender, RoutedEventArgs e)
    {
        _manager.Settings.Language = _manager.Settings.Language == "en" ? "ru" : "en";
        _manager.SaveSettings();
        RefreshLocalizedText();
    }

    private void OnQuickThemeSystem(object sender, RoutedEventArgs e)
    {
        _manager.Settings.Theme = AppThemePreference.System;
        _manager.SaveSettings();
        ApplyThemeAndBackdrop();
    }

    private void OnQuickThemeDark(object sender, RoutedEventArgs e)
    {
        _manager.Settings.Theme = AppThemePreference.Dark;
        _manager.SaveSettings();
        ApplyThemeAndBackdrop();
    }

    private void OnQuickThemeLight(object sender, RoutedEventArgs e)
    {
        _manager.Settings.Theme = AppThemePreference.Light;
        _manager.SaveSettings();
        ApplyThemeAndBackdrop();
    }

    private void OnWelcomeGlassClear(object sender, RoutedEventArgs e)
    {
        _manager.Settings.GlassLook = "clear";
        _manager.Settings.EnableTransparency = true;
        _manager.SaveSettings();
        ApplyThemeAndBackdrop();
    }

    private void OnWelcomeGlassTinted(object sender, RoutedEventArgs e)
    {
        _manager.Settings.GlassLook = "tinted";
        _manager.Settings.EnableTransparency = true;
        _manager.SaveSettings();
        ApplyThemeAndBackdrop();
    }

    private void OnQuickPrefChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        _manager.Settings.AutoStart = ToggleQuickAutoStart.IsChecked == true;
        _manager.Settings.StartMinimized = ToggleQuickStartMin.IsChecked == true;
        _manager.Settings.ShowConnectionPopup = ToggleQuickPopup.IsChecked == true;
        AutoStartService.SetEnabled(_manager.Settings.AutoStart, _manager.Settings.StartMinimized);
        _manager.SaveSettings();
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (_currentStep < TotalSteps - 1)
            GoToStep(_currentStep + 1);
        else
            AnimateExitAndFinish();
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => GoToStep(_currentStep - 1);
    private void OnSkipClick(object sender, RoutedEventArgs e) => AnimateExitAndFinish();

    private void OnDot0Click(object sender, MouseButtonEventArgs e) => GoToStep(0);
    private void OnDot1Click(object sender, MouseButtonEventArgs e) => GoToStep(1);
    private void OnDot2Click(object sender, MouseButtonEventArgs e) => GoToStep(2);
    private void OnDot3Click(object sender, MouseButtonEventArgs e) => GoToStep(3);

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Right:
            case Key.Enter:
                OnNextClick(sender, e);
                e.Handled = true;
                break;
            case Key.Left:
                if (_currentStep > 0) OnBackClick(sender, e);
                e.Handled = true;
                break;
            case Key.Escape:
                OnSkipClick(sender, e);
                e.Handled = true;
                break;
        }
    }
}

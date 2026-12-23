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
    private const int TotalSteps = 5;
    private const double ThemeSegWidth = 108.0;

    private readonly AirPodsManager _manager;
    private readonly Action _onCompleted;
    private readonly bool _startFromOpenCase;
    private readonly string? _explicitFramesDir;
    private readonly CaseFrameSequencePlayer _casePlayer = new();

    private readonly SpringValue _themeSegmentX = new(0.0, 0.84, 0.26);
    private readonly SpringValue _modePillX = new(0.0, 0.84, 0.28);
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
        ListeningMode.Transparency,
        ListeningMode.NoiseCancellation
    ];
    private readonly List<Button> _modeButtons = new(4);
    private readonly List<System.Windows.Shapes.Path> _modeIconPaths = new(4);
    private readonly List<TextBlock> _modeLabels = new(4);
    private double _modeSegmentWidth = 104.0;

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
    private bool _hasAutoAdvancedToSlide1;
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

        _dots = [Dot0, Dot1, Dot2, Dot3, Dot4];
        _featRows = [FeatRow0, FeatRow1, FeatRow2, FeatRow3];
        _featTransforms = [FeatRow0Y, FeatRow1Y, FeatRow2Y, FeatRow3Y];

        SetupSprings();
        LoadStaticIconsAndResolveVisual();

        SpringInteraction.AttachPressScale(BtnSlide0Start, 0.96);
        SpringInteraction.AttachPressScale(BtnSlide1Continue, 0.96);
        SpringInteraction.AttachPressScale(BtnSlide2Continue, 0.96);
        SpringInteraction.AttachPressScale(BtnSlide3Continue, 0.96);
        SpringInteraction.AttachPressScale(BtnSlide4Finish, 0.96);
        SpringInteraction.AttachPressScale(BtnQuietBack, 0.95);
        SpringInteraction.AttachPressScale(BtnLangToggle, 0.94);
        SpringInteraction.AttachPressScale(BtnClose, 0.90);
        SpringInteraction.AttachPressScale(BtnWelcomeAccentBlue, 0.96);
        SpringInteraction.AttachPressScale(BtnWelcomeAccentWhite, 0.96);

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
        ConfigureSlide1ModesForCurrentDevice(snapPill: true);

        if (!SpringScheduler.ShouldReduceMotion && _sequenceSet is not null)
        {
            Slide0.Opacity = 0;
            Slide0Y.Y = 8;
        }
        else
        {
            Slide0.Opacity = 1;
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
            CaseShadow.Opacity = 0.70;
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
                Slide0Y.Y = 0;
                _hasShownSlide0Intro = true;
                return;
            }

            int startFrame = _startFromOpenCase ? staticOpenFrame : 0;
            _openCompletedAtFinalFrame = false;

            bool started = _casePlayer.Play(
                WelcomeHeroImage,
                _sequenceSet.OpenDirectory,
                startFrame,
                lastOpenFrame,
                fps: 60.0,
                showFirstFrameImmediately: true,
                blendImage: WelcomeHeroCrossfadeImage,
                onFrameShown: null,
                onCompleted: () =>
                {
                    _openCompletedAtFinalFrame = true;
                    if (!_hasAutoAdvancedToSlide1 && _currentStep == 0 && !_isClosingAnimated && !_isTransitioningToReveal)
                    {
                        _hasAutoAdvancedToSlide1 = true;
                        GoToStep(1);
                    }
                });

            if (started)
            {
                ScheduleSlide0IntroReveal();
                return;
            }
        }

        ShowStaticModelHero(fadeIn: !SpringScheduler.ShouldReduceMotion);
        Slide0.Opacity = 1;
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

                AnimateOpacity(Slide0, 0.0, 1.0, 340);
                AnimateTranslateY(Slide0Y, 8.0, 0.0, 360);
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

        var searchRoots = CaseAnimationResolver.BuildDefaultSearchRoots(explicitFramesDir: _explicitFramesDir);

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
                WelcomeHeroImage.Width = 428;
                WelcomeHeroImage.Height = 462;
                WelcomeHeroImage.Margin = new Thickness(0);
                WelcomeHeroImage.VerticalAlignment = VerticalAlignment.Center;
                CaseShadow.Margin = new Thickness(0, 318, 0, 0);
                WelcomeHeroImage.Source = firstBmp;
                return;
            }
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

        // Static hero.png is tightly cropped (unlike 428x462 uncropped sequence frames),
        // so size it to 196x196 cleanly above both Slide 0 (302 DIP) and Slide 1 (268 DIP).
        WelcomeHeroImage.Width = 196;
        WelcomeHeroImage.Height = 196;
        WelcomeHeroImage.Margin = new Thickness(0, 108, 0, 0);
        WelcomeHeroImage.VerticalAlignment = VerticalAlignment.Top;
        CaseShadow.Margin = new Thickness(0, 304, 0, 0);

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

            ConfigureSlide1ModesForCurrentDevice(snapPill: false);
        });
    }

    private void ConfigureSlide1ModesForCurrentDevice(bool snapPill)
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

        ListeningMode[] desiredModes;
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
                ModeSegmentStack.Visibility = Visibility.Collapsed;
                TxtActiveModeDesc.Visibility = Visibility.Collapsed;
                NoModesCard.Visibility = Visibility.Visible;
                TxtNoModesNotice.Text = loc.WelcomeNoModesNotice(AirPodsModelCatalog.GetInfo(state.ResolvedModel).DisplayName);
                return;
            }

            desiredModes = modes.ToArray();
        }
        else
        {
            desiredModes = [ListeningMode.Off, ListeningMode.Transparency, ListeningMode.Adaptive, ListeningMode.NoiseCancellation];
        }

        ModeSegmentStack.Visibility = Visibility.Visible;
        TxtActiveModeDesc.Visibility = Visibility.Visible;
        NoModesCard.Visibility = Visibility.Collapsed;

        bool modesChanged = !desiredModes.SequenceEqual(_activeSlide1Modes) || _modeButtons.Count != desiredModes.Length;
        _activeSlide1Modes = desiredModes;

        ListeningMode activeMode = isLiveControl && state.EffectiveListeningMode.HasValue && _activeSlide1Modes.Contains(state.EffectiveListeningMode.Value)
            ? state.EffectiveListeningMode.Value
            : _activeSlide1Modes[Math.Clamp(_selectedModeIndex, 0, _activeSlide1Modes.Length - 1)];

        _selectedModeIndex = Math.Max(0, Array.IndexOf(_activeSlide1Modes, activeMode));

        if (modesChanged)
            RebuildSlide1ModeButtons();
        else
            UpdateSlide1ModeButtonLabels();

        UpdateSlide1ModeSelection(snapPill || modesChanged);
    }

    internal int ActiveSlide1ModeCount => _activeSlide1Modes.Length;

    internal void SelectModeForDocs(int idx)
    {
        if (_activeSlide1Modes.Length == 0) return;
        _selectedModeIndex = Math.Clamp(idx, 0, _activeSlide1Modes.Length - 1);
        UpdateSlide1ModeSelection(snapPill: false);
    }

    internal CaseAnimationSequenceSet? TryResolveDocsSequenceSet()
    {
        string? discoveredLocal = _explicitFramesDir;
        if (string.IsNullOrWhiteSpace(discoveredLocal))
        {
            string? dir = AppContext.BaseDirectory;
            for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(dir); depth++)
            {
                string candidate = Path.Combine(dir, "local-assets", "CaseAnimation");
                if (Directory.Exists(candidate))
                {
                    discoveredLocal = candidate;
                    break;
                }
                dir = Directory.GetParent(dir)?.FullName;
            }
            if (string.IsNullOrWhiteSpace(discoveredLocal))
            {
                string cwdCandidate = Path.Combine(Environment.CurrentDirectory, "local-assets", "CaseAnimation");
                if (Directory.Exists(cwdCandidate))
                    discoveredLocal = cwdCandidate;
            }
        }

        var roots = CaseAnimationResolver.BuildDefaultSearchRoots(explicitFramesDir: discoveredLocal);
        var set = CaseAnimationResolver.TryResolve(
            AirPodsModel.AirPodsPro2UsbC,
            AirPodsColor.White,
            isDeviceKnown: true,
            roots,
            requireReveal: false);
        if (set is not null)
        {
            _sequenceSet = set;
            _casePlayer.Stop();
            WelcomeHeroImage.Width = 428;
            WelcomeHeroImage.Height = 462;
            WelcomeHeroImage.Margin = new Thickness(0);
            WelcomeHeroImage.VerticalAlignment = VerticalAlignment.Center;
            CaseShadow.Margin = new Thickness(0, 318, 0, 0);
            CaseShadow.Opacity = 0.70;
            CaseStageHost.Visibility = Visibility.Visible;
            CaseStageHost.Opacity = 1.0;
        }
        return set;
    }

    internal void ShowDocsSequenceFrame(string directory, int frameIndex, double shadowOpacity)
    {
        _casePlayer.ShowStaticFrame(WelcomeHeroImage, directory, frameIndex);
        WelcomeHeroImage.Opacity = 1.0;
        CaseShadow.Opacity = shadowOpacity;
    }

    internal void PrepareForDocsExport(bool keepSequenceIfAvailable = false)
    {
        if (keepSequenceIfAvailable && TryResolveDocsSequenceSet() is not null)
        {
            _currentStep = 0;
            ShowExclusiveSlide(Slide0, Slide0Y);
            Slide0.Opacity = 1.0;
            Slide0Y.Y = 0.0;
            QuietFooterBar.Visibility = Visibility.Collapsed;
            UpdateStepIndicators();
            UpdateDotBrushes();
            return;
        }

        _sequenceSet = null;
        ShowStaticModelHero(fadeIn: false);
        _currentStep = 0;
        ShowExclusiveSlide(Slide0, Slide0Y);
        Slide0.Opacity = 1.0;
        Slide0Y.Y = 0.0;
        QuietFooterBar.Visibility = Visibility.Collapsed;
        UpdateStepIndicators();
        UpdateDotBrushes();
    }

    internal void SetSlideForDocs(int step)
    {
        int clamped = Math.Clamp(step, 0, TotalSteps - 1);
        _currentStep = clamped;
        UpdateStepIndicators();
        UpdateDotBrushes();
        QuietFooterBar.Visibility = clamped is >= 1 and <= 3 ? Visibility.Visible : Visibility.Collapsed;
        QuietFooterBar.Opacity = 1.0;

        Grid active;
        TranslateTransform activeY;
        if (clamped == 0)
        {
            CaseStageHost.Visibility = Visibility.Visible;
            CaseStageHost.Opacity = 1.0;
            active = Slide0;
            activeY = Slide0Y;
        }
        else if (clamped == 1)
        {
            CaseStageHost.Visibility = Visibility.Visible;
            CaseStageHost.Opacity = 1.0;
            ConfigureSlide1ModesForCurrentDevice(snapPill: true);
            active = Slide1;
            activeY = Slide1Y;
        }
        else if (clamped == 2)
        {
            CaseStageHost.Visibility = Visibility.Collapsed;
            UpdateQuickSelectorHighlights(snapThemePill: true);
            active = Slide2;
            activeY = Slide2Y;
        }
        else if (clamped == 3)
        {
            CaseStageHost.Visibility = Visibility.Collapsed;
            active = Slide3;
            activeY = Slide3Y;
        }
        else
        {
            CaseStageHost.Visibility = Visibility.Collapsed;
            active = Slide4;
            activeY = Slide4Y;
        }

        // Snap opacity/Y deterministically (no wall-clock WPF DoubleAnimation fighting the 30fps loop)
        Grid[] allSlides = [Slide0, Slide1, Slide2, Slide3, Slide4];
        foreach (var g in allSlides)
        {
            bool isTarget = ReferenceEquals(g, active);
            g.BeginAnimation(OpacityProperty, null);
            g.Visibility = isTarget ? Visibility.Visible : Visibility.Collapsed;
            g.IsHitTestVisible = isTarget;
            g.Opacity = isTarget ? 1.0 : 0.0;
        }
        activeY.BeginAnimation(TranslateTransform.YProperty, null);
        activeY.Y = 0.0;
    }

    private void RebuildSlide1ModeButtons()
    {
        ModeButtonsRow.Children.Clear();
        ModeLabelsRow.Children.Clear();
        _modeButtons.Clear();
        _modeIconPaths.Clear();
        _modeLabels.Clear();

        int count = Math.Max(1, _activeSlide1Modes.Length);
        _modeSegmentWidth = count switch
        {
            <= 2 => 138.0,
            3 => 116.0,
            _ => 104.0
        };

        double totalWidth = _modeSegmentWidth * count;
        ModeSegmentGrid.Width = totalWidth;
        ModeLabelsRow.Width = totalWidth;
        ModeActivePill.Width = _modeSegmentWidth;

        for (int i = 0; i < _activeSlide1Modes.Length; i++)
        {
            int idx = i;
            var mode = _activeSlide1Modes[i];
            string iconKey = mode switch
            {
                ListeningMode.Off => "IconModeOff",
                ListeningMode.Transparency => "IconModeTransparency",
                ListeningMode.Adaptive => "IconModeAdaptive",
                ListeningMode.NoiseCancellation => "IconModeAnc",
                _ => "IconModeOff"
            };

            var iconPath = new System.Windows.Shapes.Path
            {
                Data = (Geometry)Application.Current.Resources[iconKey],
                Width = 23,
                Height = 23,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var btn = new Button
            {
                Height = 48,
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Content = iconPath,
                ToolTip = Loc.Current.FormatModeLabel(mode),
                Template = CreateTransparentPillSegmentTemplate()
            };
            btn.Click += async (_, _) =>
            {
                _selectedModeIndex = idx;
                UpdateSlide1ModeSelection(snapPill: false);
                if (_manager.CurrentState.IsConnected && _manager.CurrentState.IsAdvancedControlAvailable)
                {
                    await _manager.SetListeningModeAsync(mode);
                }
            };

            var lbl = new TextBlock
            {
                Text = Loc.Current.FormatModeLabel(mode),
                FontFamily = (FontFamily)Application.Current.Resources["AerisTextFont"],
                FontSize = count >= 4 ? 11.2 : 12.0,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(2, 0, 2, 0),
                Cursor = Cursors.Hand
            };
            lbl.MouseLeftButtonUp += async (_, _) =>
            {
                _selectedModeIndex = idx;
                UpdateSlide1ModeSelection(snapPill: false);
                if (_manager.CurrentState.IsConnected && _manager.CurrentState.IsAdvancedControlAvailable)
                {
                    await _manager.SetListeningModeAsync(mode);
                }
            };

            _modeButtons.Add(btn);
            _modeIconPaths.Add(iconPath);
            _modeLabels.Add(lbl);
            ModeButtonsRow.Children.Add(btn);
            ModeLabelsRow.Children.Add(lbl);
        }
    }

    private static ControlTemplate CreateTransparentPillSegmentTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        grid.AppendChild(cp);
        template.VisualTree = grid;
        return template;
    }

    private void UpdateSlide1ModeButtonLabels()
    {
        for (int i = 0; i < _modeLabels.Count && i < _activeSlide1Modes.Length; i++)
        {
            string label = Loc.Current.FormatModeLabel(_activeSlide1Modes[i]);
            _modeLabels[i].Text = label;
            _modeButtons[i].ToolTip = label;
        }
    }

    private void UpdateSlide1ModeSelection(bool snapPill)
    {
        if (_activeSlide1Modes.Length == 0 || _modeButtons.Count == 0) return;

        bool isDark = ThemeService.ResolveIsDark(_manager.Settings.Theme);
        var activeIconFill = FreezeBrush(isDark ? Color.FromRgb(0x11, 0x12, 0x15) : Color.FromRgb(0x14, 0x15, 0x19));
        var inactiveIconFill = FreezeBrush(isDark ? Color.FromRgb(0xC8, 0xCC, 0xD4) : Color.FromRgb(0x52, 0x56, 0x62));
        var activeLblFg = FreezeBrush(isDark ? Color.FromRgb(0xF7, 0xFA, 0xFF) : Color.FromRgb(0x14, 0x15, 0x19));
        var inactiveLblFg = FreezeBrush(isDark ? Color.FromRgb(0x8E, 0x92, 0x9E) : Color.FromRgb(0x66, 0x6A, 0x76));

        int idx = Math.Clamp(_selectedModeIndex, 0, _activeSlide1Modes.Length - 1);
        double targetX = idx * _modeSegmentWidth;

        if (snapPill || SpringScheduler.ShouldReduceMotion)
            _modePillX.SnapTo(targetX);
        else
            _modePillX.SetTarget(targetX);

        for (int i = 0; i < _modeIconPaths.Count; i++)
        {
            bool active = i == idx;
            _modeIconPaths[i].Fill = active ? activeIconFill : inactiveIconFill;
            if (i < _modeLabels.Count)
            {
                _modeLabels[i].Foreground = active ? activeLblFg : inactiveLblFg;
                _modeLabels[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        UpdateActiveModeDescription(_activeSlide1Modes[idx]);
    }

    private void SetupSprings()
    {
        _themeSegmentX.Updated = (x, _) => ThemeSegmentX.X = x;
        _modePillX.Updated = (x, _) => ModeActivePillX.X = x;

        for (int i = 0; i < TotalSteps; i++)
        {
            int idx = i;
            _dotWidths[i] = new SpringValue(i == 0 ? 16.0 : 5.0, 0.84, 0.24)
            {
                Updated = (w, _) => _dots[idx].Width = Math.Max(5.0, w)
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
            TxtAppearanceTitle.Foreground = primaryBrush;
            TxtStep3Title.Foreground = primaryBrush;
            TxtStep4Title.Foreground = primaryBrush;
            TxtBrandName.Foreground = primaryBrush;
        }
        else
        {
            WindowSurface.SetResourceReference(Border.BackgroundProperty, "WindowTintBrush");
            TxtStep1Title.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            TxtStep2Title.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            TxtAppearanceTitle.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            TxtStep3Title.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            TxtStep4Title.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            TxtBrandName.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
        }

        // Unified pure-white pill CTA in Dark mode, dark ink pill CTA in Light mode across ALL 5 slides!
        var ctaBg = new SolidColorBrush(isDark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x16, 0x17, 0x1C));
        var ctaFg = new SolidColorBrush(isDark ? Color.FromRgb(0x11, 0x12, 0x15) : Color.FromRgb(0xF7, 0xFA, 0xFF));
        ctaBg.Freeze();
        ctaFg.Freeze();
        foreach (var btn in new[] { BtnSlide0Start, BtnSlide1Continue, BtnSlide2Continue, BtnSlide3Continue, BtnSlide4Finish })
        {
            btn.Background = ctaBg;
            btn.Foreground = ctaFg;
        }

        // Unified segmented pill bars (Slide 1 Modes & Slide 2 Appearance)
        var trackBg = new SolidColorBrush(isDark ? Color.FromRgb(0x23, 0x25, 0x2B) : Color.FromRgb(0xD3, 0xD8, 0xE2));
        var trackRim = new SolidColorBrush(isDark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0x00, 0x00, 0x00));
        var activePillBg = new SolidColorBrush(isDark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0xFF, 0xFF, 0xFF));
        trackBg.Freeze();
        trackRim.Freeze();
        activePillBg.Freeze();

        ModeSegmentOuter.Background = trackBg;
        ModeSegmentOuter.BorderBrush = trackRim;
        ModeActivePill.Background = activePillBg;

        ThemeSegmentOuter.Background = trackBg;
        ThemeSegmentOuter.BorderBrush = trackRim;
        ThemeSegmentPill.Background = activePillBg;

        GlassLookSegmentOuter.Background = trackBg;
        GlassLookSegmentOuter.BorderBrush = trackRim;

        // Unified calm studio matte cards on Slides 2, 3, 4 (adapting gracefully to Dark / Light / Liquid Glass)
        var cardBg = useAcrylic
            ? (Brush)Application.Current.Resources["SurfaceBrush"]
            : FreezeBrush(isDark ? Color.FromArgb(0xD8, 0x1B, 0x1D, 0x23) : Color.FromArgb(0xD8, 0xF5, 0xF7, 0xFA));
        var cardRim = FreezeBrush(isDark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0x00, 0x00, 0x00));
        foreach (var card in new[] { AppearanceCard, FeaturesCard, ReadyPrefsCard, NoModesCard })
        {
            card.Background = cardBg;
            card.BorderBrush = cardRim;
        }

        var iconTileBg = FreezeBrush(isDark ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0D, 0x00, 0x00, 0x00));
        var iconTileRim = FreezeBrush(isDark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));
        foreach (var tile in new[] { FeatIconBg0, FeatIconBg1, FeatIconBg2, FeatIconBg3, ReadyIconSquircle })
        {
            tile.Background = iconTileBg;
            tile.BorderBrush = iconTileRim;
        }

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

        StudioSpotlight.Opacity = isDark ? (useAcrylic ? 0.08 : 0.18) : 0.10;

        bool isPureGlass = string.Equals(activeStyle, ThemeService.StylePureGlass, StringComparison.OrdinalIgnoreCase);
        WelcomeGlassLookRow.Visibility = isPureGlass ? Visibility.Visible : Visibility.Collapsed;

        UpdateSlide1ModeSelection(snapPill: true);
        UpdateDotBrushes();
        UpdateQuickSelectorHighlights(snapThemePill: !_hasInitializedThemePill);
        _hasInitializedThemePill = true;
        RebuildWelcomeStylePicker();
        UpdateAmbientLoopState();
    }

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static RadialGradientBrush CreateCaseShadowBrush(bool isDark)
    {
        var brush = new RadialGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(isDark ? (byte)0x5A : (byte)0x30, 0, 0, 0), 0.0),
            new(Color.FromArgb(isDark ? (byte)0x22 : (byte)0x12, 0, 0, 0), 0.56),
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
        Color ringCol = isDark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x16, 0x17, 0x1C);

        foreach (var preset in StyleView.BackgroundStylePresets)
        {
            bool selected = string.Equals(activeStyle, preset.Key, StringComparison.OrdinalIgnoreCase);
            var palette = ThemeService.GetAuraPalette(preset.Key, curAccent, isDark);
            var card = StyleView.CreateGalleryCard(
                preset.Key,
                palette,
                ringCol,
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
                cardHeight: 48);
            card.Margin = new Thickness(4, 3.5, 4, 3.5);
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

        if (_isTransitioningToReveal && clamped == 1)
            return;

        int previousStep = _currentStep;
        _currentStep = clamped;
        _isTransitioningToReveal = false;
        CancelTransitionCts();

        RefreshNavControls();
        QuietFooterBar.Visibility = _currentStep >= 1 ? Visibility.Visible : Visibility.Collapsed;
        UpdateStepIndicators();
        UpdateDotBrushes();
        UpdateAmbientLoopState();

        if (previousStep == 0 && clamped == 1)
        {
            TransitionSlide0ToSlide1();
            return;
        }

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
                CaseShadow.Opacity = 0.70;
            }
            ShowExclusiveSlide(Slide0, Slide0Y);
        }
        else if (clamped == 1)
        {
            ConfigureSlide1ModesForCurrentDevice(snapPill: true);
            if (_sequenceSet is { HasReveal: true })
            {
                int lastReveal = _sequenceSet.RevealFrameCount - 1;
                _casePlayer.ShowStaticFrame(WelcomeHeroImage, _sequenceSet.RevealDirectory!, lastReveal);
                CaseShadow.Opacity = 0.0;
            }
            ShowExclusiveSlide(Slide1, Slide1Y);
        }
        else if (clamped == 2)
        {
            ShowExclusiveSlide(Slide2, Slide2Y);
            UpdateQuickSelectorHighlights(snapThemePill: true);
        }
        else if (clamped == 3)
        {
            ShowExclusiveSlide(Slide3, Slide3Y);
            if (!SpringScheduler.ShouldReduceMotion)
                TriggerFeatureRowsStagger();
        }
        else
        {
            ShowExclusiveSlide(Slide4, Slide4Y);
        }
    }

    private void TransitionSlide0ToSlide1()
    {
        _hasAutoAdvancedToSlide1 = true;
        ConfigureSlide1ModesForCurrentDevice(snapPill: true);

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

            ShowExclusiveSlide(Slide1, Slide1Y);
            return;
        }

        _isTransitioningToReveal = true;
        _revealTitleShown = false;
        var cts = ResetTransitionCts();
        var ct = cts.Token;

        // Hide quiet footer until Reveal reaches frame 041 along with Slide 1
        QuietFooterBar.Visibility = Visibility.Collapsed;

        Slide0.IsHitTestVisible = false;
        Slide1.Visibility = Visibility.Visible;
        Slide1.Opacity = 0;
        Slide1.IsHitTestVisible = false;
        Slide1Y.Y = 10;
        Slide2.Visibility = Visibility.Collapsed;
        Slide3.Visibility = Visibility.Collapsed;
        Slide4.Visibility = Visibility.Collapsed;

        AnimateOpacity(Slide0, Slide0.Opacity, 0.0, 110);

        bool atNaturalSeam = _openCompletedAtFinalFrame && !_casePlayer.IsPlaying;
        string revealDir = _sequenceSet.RevealDirectory!;
        int lastRevealFrame = _sequenceSet.RevealFrameCount - 1;
        int titleRevealFrame = Math.Min(CaseAnimationResolver.DefaultRevealTitleFrame, lastRevealFrame);

        _ = Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                await Task.Delay(115, ct);
                if (ct.IsCancellationRequested || _currentStep != 1) return;
                Slide0.Visibility = Visibility.Collapsed;

                if (atNaturalSeam)
                {
                    StartRevealSequence(revealDir, lastRevealFrame, titleRevealFrame);
                }
                else
                {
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
        AnimateOpacity(CaseShadow, CaseShadow.Opacity, 0.0, 320);

        bool started = _casePlayer.Play(
            WelcomeHeroImage,
            revealDir,
            startFrame: 0,
            endFrame: lastRevealFrame,
            fps: 60.0,
            showFirstFrameImmediately: !alreadyShowingZero,
            blendImage: WelcomeHeroCrossfadeImage,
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
        QuietFooterBar.Visibility = Visibility.Visible;
        if (SpringScheduler.ShouldReduceMotion)
        {
            Slide1.Opacity = 1.0;
            Slide1Y.Y = 0.0;
            QuietFooterBar.Opacity = 1.0;
        }
        else
        {
            AnimateOpacity(Slide1, 0.0, 1.0, 300);
            AnimateTranslateY(Slide1Y, 10.0, 0.0, 320);
            AnimateOpacity(QuietFooterBar, 0.0, 1.0, 300);
        }
    }

    private void ShowExclusiveSlide(Grid active, TranslateTransform activeY)
    {
        Grid[] all = [Slide0, Slide1, Slide2, Slide3, Slide4];
        foreach (var g in all)
        {
            bool isTarget = ReferenceEquals(g, active);
            g.BeginAnimation(OpacityProperty, null);
            g.Visibility = isTarget ? Visibility.Visible : Visibility.Collapsed;
            g.IsHitTestVisible = isTarget;
            if (isTarget)
            {
                if (SpringScheduler.ShouldReduceMotion)
                {
                    g.Opacity = 1.0;
                    activeY.Y = 0.0;
                }
                else
                {
                    AnimateOpacity(g, 0.0, 1.0, 240);
                    AnimateTranslateY(activeY, 8.0, 0.0, 260);
                }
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
            for (int i = 0; i < TotalSteps; i++)
                _dotWidths[i].SnapTo(i == _currentStep ? 16.0 : 5.0);
        }
        else
        {
            for (int i = 0; i < TotalSteps; i++)
                _dotWidths[i].SetTarget(i == _currentStep ? 16.0 : 5.0);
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
            _featRowY[i].SnapTo(14.0 + i * 4.0);
            _featRowOpacity[i].SnapTo(0.0);
        }

        Dispatcher.BeginInvoke(async () =>
        {
            for (int i = 0; i < 4; i++)
            {
                if (_currentStep != 3) return;
                _featRowY[i].SetTarget(0.0);
                _featRowOpacity[i].SetTarget(1.0);
                await Task.Delay(45);
            }
        });
    }

    private void UpdateActiveModeDescription(ListeningMode mode)
    {
        var loc = Loc.Current;
        TxtActiveModeDesc.Text = mode switch
        {
            ListeningMode.Off => loc.WelcomeModeShortOff,
            ListeningMode.Transparency => loc.WelcomeModeShortTransparency,
            ListeningMode.Adaptive => loc.WelcomeModeShortAdaptive,
            ListeningMode.NoiseCancellation => loc.WelcomeModeShortAnc,
            _ => loc.WelcomeModeShortTransparency
        };
    }

    private void UpdateDotBrushes()
    {
        bool isDark = ThemeService.ResolveIsDark(_manager.Settings.Theme);
        var activeBrush = FreezeBrush(isDark ? Color.FromArgb(0xE8, 0xF5, 0xF5, 0xF7) : Color.FromArgb(0xCC, 0x16, 0x17, 0x1C));
        var inactiveBrush = FreezeBrush(isDark ? Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x28, 0x00, 0x00, 0x00));
        for (int i = 0; i < TotalSteps; i++)
            _dots[i].Background = i == _currentStep ? activeBrush : inactiveBrush;
    }

    private void RefreshNavControls()
    {
        var loc = Loc.Current;
        BtnSlide0Start.Content = loc.WelcomeBegin;
        BtnSlide1Continue.Content = loc.WelcomeContinue;
        BtnSlide2Continue.Content = loc.WelcomeContinue;
        BtnSlide3Continue.Content = loc.WelcomeContinue;
        BtnSlide4Finish.Content = loc.WelcomeStart;
        TxtQuietBack.Text = loc.Back;
    }

    private void RefreshLocalizedText()
    {
        var loc = Loc.Current;
        loc.Language = _manager.Settings.Language;

        Title = $"Aeris — {loc.WelcomeStep1Title}";
        TxtLangCode.Text = _manager.Settings.Language == "en" ? "EN" : "RU";

        TxtStep1Title.Text = loc.WelcomeStep1Title;
        TxtStep1Body.Text = loc.WelcomeStep1Body;
        TxtStep2Title.Text = loc.WelcomeListeningModesTitle;

        TxtAppearanceTitle.Text = loc.WelcomeAppearanceTitle;
        TxtAppearanceBody.Text = loc.WelcomeAppearanceBody;
        BtnThemeSys.Content = loc.ThemeSystem;
        BtnThemeDark.Content = loc.ThemeDark;
        BtnThemeLight.Content = loc.ThemeLight;
        BtnGlassClear.Content = loc.GlassLookClear;
        BtnGlassTinted.Content = loc.GlassLookTinted;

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
        LblQuickAccent.Text = loc.AccentColorLabel;
        LblWelcomeAccentBlue.Text = loc.IsEn ? "Blue" : "Синий";
        LblWelcomeAccentWhite.Text = loc.IsEn ? "White" : "Белый";
        UpdateWelcomeAccentButtons();

        ConfigureSlide1ModesForCurrentDevice(snapPill: true);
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
        bool isDark = ThemeService.ResolveIsDark(_manager.Settings.Theme);
        var activeFg = FreezeBrush(isDark ? Color.FromRgb(0x11, 0x12, 0x15) : Color.FromRgb(0x14, 0x15, 0x19));
        var inactiveFg = FreezeBrush(isDark ? Color.FromRgb(0xC8, 0xCC, 0xD4) : Color.FromRgb(0x52, 0x56, 0x62));
        var miniPillBg = FreezeBrush(isDark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0xFF, 0xFF, 0xFF));

        int idx = _manager.Settings.Theme switch
        {
            AppThemePreference.System => 0,
            AppThemePreference.Dark => 1,
            _ => 2
        };

        double targetX = idx * ThemeSegWidth;
        if (snapThemePill || SpringScheduler.ShouldReduceMotion)
            _themeSegmentX.SnapTo(targetX);
        else
            _themeSegmentX.SetTarget(targetX);

        void StyleSeg(Button btn, bool active)
        {
            btn.Foreground = active ? activeFg : inactiveFg;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
        }

        StyleSeg(BtnThemeSys, idx == 0);
        StyleSeg(BtnThemeDark, idx == 1);
        StyleSeg(BtnThemeLight, idx == 2);

        bool isClear = ThemeService.ResolveGlassLookIsClear(_manager.Settings.GlassLook);
        BtnGlassClear.Background = isClear ? miniPillBg : Brushes.Transparent;
        BtnGlassClear.Foreground = isClear ? activeFg : inactiveFg;
        BtnGlassClear.FontWeight = isClear ? FontWeights.SemiBold : FontWeights.Medium;

        BtnGlassTinted.Background = !isClear ? miniPillBg : Brushes.Transparent;
        BtnGlassTinted.Foreground = !isClear ? activeFg : inactiveFg;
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

    private void OnWelcomeAccentBlueClick(object sender, RoutedEventArgs e) => ApplyWelcomeAccent(ThemeService.AccentBlueHex);
    private void OnWelcomeAccentWhiteClick(object sender, RoutedEventArgs e) => ApplyWelcomeAccent(ThemeService.AccentWhiteHex);

    private void ApplyWelcomeAccent(string hex)
    {
        _manager.Settings.AccentColorHex = hex;
        _manager.SaveSettings();
        ApplyThemeAndBackdrop();
        UpdateWelcomeAccentButtons();
    }

    private void UpdateWelcomeAccentButtons()
    {
        bool isDark = ThemeService.ResolveIsDark(_manager.Settings.Theme);
        string cur = _manager.Settings.AccentColorHex ?? ThemeService.AccentBlueHex;
        bool isWhite = ThemeService.IsWhiteAccent(cur);
        bool isBlue = !isWhite;

        var surfaceMuted = (Brush)Application.Current.Resources["SurfaceMutedBrush"];
        var primaryText = (Brush)Application.Current.Resources["PrimaryTextBrush"];
        var secondaryText = (Brush)Application.Current.Resources["SecondaryTextBrush"];
        var rim = (Brush)Application.Current.Resources["GlassRimBrush"];

        // Studio pearlescent white orb on Dark, graphite carbon orb on Light
        var whiteOrb = new RadialGradientBrush(
            isDark ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x48, 0x4A, 0x52),
            isDark ? Color.FromRgb(0xC8, 0xCC, 0xD4) : Color.FromRgb(0x16, 0x17, 0x1B))
        {
            Center = new Point(0.32, 0.28),
            GradientOrigin = new Point(0.32, 0.28),
            RadiusX = 0.78,
            RadiusY = 0.78
        };
        whiteOrb.Freeze();
        DotWelcomeAccentWhite.Fill = whiteOrb;

        // Blue card: soft translucent sapphire glass wash + crisp blue rim when active
        BtnWelcomeAccentBlue.Background = isBlue
            ? FreezeBrush(isDark ? Color.FromArgb(0x28, 0x0A, 0x84, 0xFF) : Color.FromArgb(0x1C, 0x00, 0x7A, 0xFF))
            : surfaceMuted;
        BtnWelcomeAccentBlue.BorderBrush = isBlue
            ? FreezeBrush(isDark ? Color.FromArgb(0xCC, 0x2E, 0x98, 0xFF) : Color.FromRgb(0x00, 0x7A, 0xFF))
            : rim;
        BtnWelcomeAccentBlue.BorderThickness = new Thickness(isBlue ? 1.35 : 0.8);
        LblWelcomeAccentBlue.Foreground = isBlue ? primaryText : secondaryText;
        CheckWelcomeAccentBlue.Visibility = isBlue ? Visibility.Visible : Visibility.Collapsed;

        // White card: crisp luminous white glass wash on Dark / graphite wash on Light when active
        BtnWelcomeAccentWhite.Background = isWhite
            ? FreezeBrush(isDark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0x1C, 0x1C, 0x1E))
            : surfaceMuted;
        BtnWelcomeAccentWhite.BorderBrush = isWhite
            ? FreezeBrush(isDark ? Color.FromArgb(0xD8, 0xF5, 0xF5, 0xF7) : Color.FromRgb(0x1C, 0x1C, 0x1E))
            : rim;
        BtnWelcomeAccentWhite.BorderThickness = new Thickness(isWhite ? 1.35 : 0.8);
        LblWelcomeAccentWhite.Foreground = isWhite ? primaryText : secondaryText;
        CheckWelcomeAccentWhite.Stroke = FreezeBrush(isDark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x1C, 0x1C, 0x1E));
        CheckWelcomeAccentWhite.Visibility = isWhite ? Visibility.Visible : Visibility.Collapsed;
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
    private void OnDot4Click(object sender, MouseButtonEventArgs e) => GoToStep(4);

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

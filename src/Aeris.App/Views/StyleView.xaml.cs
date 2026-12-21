using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Aeris.App.DesignSystem;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.Core.Models;
using Aeris.Windows.Services;

namespace Aeris.App.Views;

public partial class StyleView : UserControl
{
    public static readonly (string Key, Func<Loc, string> Label)[] BackgroundStylePresets =
    [
        (ThemeService.StyleObsidian, l => l.StyleObsidian),
        (ThemeService.StylePureGlass, l => l.StylePureGlass),
        (ThemeService.StyleAuroraBlue, l => l.StyleAuroraBlue),
        (ThemeService.StyleNorthern, l => l.StyleNorthern),
        (ThemeService.StyleTwilight, l => l.StyleTwilight),
        (ThemeService.StyleEmber, l => l.StyleEmber)
    ];

    private static readonly (string Hex, string TooltipRu, string TooltipEn)[] AccentPresets =
    [
        ("#0A84FF", "Синий", "Blue"),
        ("#5E5CE6", "Индиго", "Indigo"),
        ("#BF5AF2", "Фиолетовый", "Purple"),
        ("#FF375F", "Розовый", "Pink"),
        ("#FF9F0A", "Оранжевый", "Orange"),
        ("#30D158", "Зелёный", "Green"),
        ("#38BDF8", "Небесный", "Sky")
    ];

    private readonly DispatcherTimer _blurSaveDebounce;
    private AirPodsManager? _manager;
    private bool _isLoading;

    public event EventHandler? BackRequested;
    public event EventHandler? AppearanceChanged;
    public event EventHandler? OpacityChanged;

    public StyleView()
    {
        InitializeComponent();
        SpringInteraction.AttachPressScale(BackButton, 0.90);

        _blurSaveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _blurSaveDebounce.Tick += (_, _) =>
        {
            _blurSaveDebounce.Stop();
            _manager?.SaveSettings();
        };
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

            TitleLabel.Text = loc.StyleTitle;
            LblBgStyle.Text = loc.BackgroundStyleLabel.ToUpperInvariant();
            LblAccentColor.Text = loc.AccentColorLabel.ToUpperInvariant();
            HdrStyleGlass.Text = loc.SectionStyleGlass;
            HdrStyleAssets.Text = loc.SectionStyleAssets;

            BtnThemeSys.Content = loc.ThemeSystem;
            BtnThemeDark.Content = loc.ThemeDark;
            BtnThemeLight.Content = loc.ThemeLight;

            LblAnimatedBg.Text = loc.AnimatedBackgroundLabel;
            LblTransparency.Text = loc.TransparencyLabel;
            LblGlassClear.Text = loc.GlassLookClear;
            LblGlassTinted.Text = loc.GlassLookTinted;
            TxtGlassLookHint.Text = loc.GlassLookDescription;
            LblGlassTone.Text = loc.GlassToneLabel;
            BtnToneAuto.Content = loc.GlassToneAuto;
            BtnToneDark.Content = loc.GlassToneDark;
            BtnToneLight.Content = loc.GlassToneLight;
            LblBlur.Text = loc.BlurIntensityLabel;
            LblReduceMotion.Text = loc.ReduceMotionLabel;

            LblModelOverride.Text = loc.ModelOverrideLabel;
            LblColorOverride.Text = loc.ColorOverrideLabel;
            BtnCustomAssets.Content = loc.OpenCustomAssets;
            BtnCustomIcons.Content = loc.OpenCustomIcons;

            ToggleAnimatedBg.IsChecked = s.AnimatedBackground;
            ToggleTransparency.IsChecked = s.EnableTransparency;
            BlurRowWrap.Visibility = s.EnableTransparency ? Visibility.Visible : Visibility.Collapsed;
            SliderBlur.Value = Math.Clamp(s.GlassOpacity, 0.0, 1.0);
            ValGlassOpacity.Text = $"{(int)Math.Round(SliderBlur.Value * 100)}%";
            ToggleReduceMotion.IsChecked = s.ReduceMotion;

            UpdateThemeButtons(s.Theme);
            UpdateGlassToneButtons(s.GlassTone);
            UpdateGlassLookPreview(s);
            BuildAppearanceSelectors(s, loc);
            PopulateDeviceOverrides(s, loc);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void UpdateThemeButtons(AppThemePreference active)
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var secondary = (Brush)Application.Current.Resources["SecondaryTextBrush"];

        void StyleBtn(Button b, bool isActive)
        {
            b.Background = isActive ? accent : Brushes.Transparent;
            b.Foreground = isActive ? Brushes.White : secondary;
            b.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium;
        }

        StyleBtn(BtnThemeSys, active == AppThemePreference.System);
        StyleBtn(BtnThemeDark, active == AppThemePreference.Dark);
        StyleBtn(BtnThemeLight, active == AppThemePreference.Light);
    }

    private void UpdateGlassToneButtons(string? tone)
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var secondary = (Brush)Application.Current.Resources["SecondaryTextBrush"];
        string norm = (tone ?? "auto").Trim().ToLowerInvariant();

        void StyleBtn(Button b, bool isActive)
        {
            b.Background = isActive ? accent : Brushes.Transparent;
            b.Foreground = isActive ? Brushes.White : secondary;
            b.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium;
        }

        StyleBtn(BtnToneAuto, norm != "dark" && norm != "light");
        StyleBtn(BtnToneDark, norm == "dark");
        StyleBtn(BtnToneLight, norm == "light");
    }

    private void UpdateGlassLookPreview(AppSettings s)
    {
        bool isClear = ThemeService.ResolveGlassLookIsClear(s.GlassLook);
        bool glassIsDark = ThemeService.ResolveGlassToneIsDark(s.Theme, s.GlassTone);
        double density = 1.0 - Math.Clamp(s.GlassOpacity, 0.0, 1.0);

        CheckGlassClear.Visibility = isClear ? Visibility.Visible : Visibility.Collapsed;
        CheckGlassTinted.Visibility = isClear ? Visibility.Collapsed : Visibility.Visible;

        byte pillAlpha = isClear
            ? (byte)Math.Clamp(36 + density * 64, 36, 108)
            : (byte)Math.Clamp(155 + density * 78, 155, 236);
        Color baseRgb = glassIsDark ? Color.FromRgb(0x16, 0x18, 0x1E) : Color.FromRgb(0xFA, 0xFC, 0xFF);
        GlassPreviewPill.Background = new SolidColorBrush(Color.FromArgb(pillAlpha, baseRgb.R, baseRgb.G, baseRgb.B));

        // Signature iOS 26 dual-diagonal razor-thin specular rim on the preview pill
        var rimBrush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF), 0.0),
                new(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), 0.48),
                new(Color.FromArgb(0x96, 0xFF, 0xFF, 0xFF), 1.0)
            },
            new Point(0, 0), new Point(1, 1));
        rimBrush.Freeze();
        GlassPreviewPill.BorderBrush = rimBrush;

        Brush iconFill = new SolidColorBrush(glassIsDark ? Color.FromRgb(0xF5, 0xF7, 0xFA) : Color.FromRgb(0x14, 0x16, 0x1C));
        GlassPreviewIcon1.Fill = iconFill;
        GlassPreviewIcon2.Fill = iconFill;
        GlassPreviewIcon3.Fill = iconFill;
    }

    private void BuildAppearanceSelectors(AppSettings s, Loc loc)
    {
        bool isDark = ThemeService.ResolveIsDark(s.Theme);
        string activeStyle = string.IsNullOrWhiteSpace(s.BackgroundStyle)
            ? ThemeService.StyleObsidian
            : s.BackgroundStyle.Trim().ToLowerInvariant();
        string curAccent = string.IsNullOrWhiteSpace(s.AccentColorHex) ? "#0A84FF" : s.AccentColorHex;
        Color accentCol = ThemeService.TryParseHexColor(curAccent, out Color ac) ? ac : Color.FromRgb(0x0A, 0x84, 0xFF);

        // 1. Lush 3x2 Apple-style Wallpaper Gallery Cards
        BgStyleGrid.Children.Clear();
        foreach (var preset in BackgroundStylePresets)
        {
            bool selected = string.Equals(activeStyle, preset.Key, StringComparison.OrdinalIgnoreCase);
            var palette = ThemeService.GetAuraPalette(preset.Key, curAccent, isDark);
            string title = preset.Label(loc);

            var tile = CreateGalleryCard(preset.Key, palette, accentCol, isDark, title, selected, () =>
            {
                if (_manager is null) return;
                _manager.Settings.BackgroundStyle = preset.Key;
                _manager.Settings.BackgroundTintHex = string.Empty;
                // Clicking "Liquid Glass" enables the live translucent Liquid Glass backdrop immediately
                if (string.Equals(preset.Key, ThemeService.StylePureGlass, StringComparison.OrdinalIgnoreCase) &&
                    !_manager.Settings.EnableTransparency)
                {
                    _manager.Settings.EnableTransparency = true;
                    _isLoading = true;
                    ToggleTransparency.IsChecked = true;
                    BlurRowWrap.Visibility = Visibility.Visible;
                    _isLoading = false;
                }
                _manager.SaveSettings();
                AppearanceChanged?.Invoke(this, EventArgs.Empty);
                BuildAppearanceSelectors(_manager.Settings, Loc.Current);
                UpdateThemeButtons(_manager.Settings.Theme);
                UpdateGlassToneButtons(_manager.Settings.GlassTone);
            });
            BgStyleGrid.Children.Add(tile);
        }

        // 2. Evenly spaced vibrant Apple Accent Color Orbs
        AccentSwatchesPanel.Children.Clear();
        foreach (var p in AccentPresets)
        {
            bool selected = string.Equals(curAccent, p.Hex, StringComparison.OrdinalIgnoreCase);
            var color = (Color)ColorConverter.ConvertFromString(p.Hex);
            var dot = CreateAccentDot(color, selected, loc.IsEn ? p.TooltipEn : p.TooltipRu, () =>
            {
                if (_manager is null) return;
                _manager.Settings.AccentColorHex = p.Hex;
                _manager.SaveSettings();
                AppearanceChanged?.Invoke(this, EventArgs.Empty);
                BuildAppearanceSelectors(_manager.Settings, Loc.Current);
                UpdateThemeButtons(_manager.Settings.Theme);
            });
            AccentSwatchesPanel.Children.Add(dot);
        }
    }

    public static StackPanel CreateGalleryCard(
        string styleKey,
        AuraPalette palette,
        Color accentCol,
        bool isDark,
        string label,
        bool selected,
        Action onClick,
        double cardHeight = 66)
    {
        const double innerRadius = 13.0;
        var previewGrid = new Grid();

        // Base studio gradient (adapts cleanly to Light vs Dark for Glass!)
        Color baseTop = palette.BaseTop;
        Color baseBot = palette.BaseBot;
        if (!isDark && styleKey == ThemeService.StylePureGlass)
        {
            baseTop = Color.FromRgb(0xF6, 0xF7, 0xFB);
            baseBot = Color.FromRgb(0xE2, 0xE6, 0xF0);
        }

        var baseGrad = new LinearGradientBrush(baseTop, baseBot, new Point(0, 0), new Point(1, 1));
        baseGrad.Freeze();
        previewGrid.Children.Add(new Rectangle
        {
            RadiusX = innerRadius,
            RadiusY = innerRadius,
            Fill = baseGrad,
            IsHitTestVisible = false
        });

        if (palette.ShowOrbs)
        {
            var orb1Brush = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0xEC, palette.Orb1.R, palette.Orb1.G, palette.Orb1.B), 0.0),
                new(Color.FromArgb(0x58, palette.Orb1.R, palette.Orb1.G, palette.Orb1.B), 0.52),
                new(Color.FromArgb(0x00, palette.Orb1.R, palette.Orb1.G, palette.Orb1.B), 1.0)
            })
            {
                Center = new Point(0.22, 0.22),
                GradientOrigin = new Point(0.22, 0.22),
                RadiusX = 0.82,
                RadiusY = 0.88
            };
            orb1Brush.Freeze();
            previewGrid.Children.Add(new Rectangle
            {
                RadiusX = innerRadius,
                RadiusY = innerRadius,
                Fill = orb1Brush,
                IsHitTestVisible = false
            });

            var orb2Brush = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0xCC, palette.Orb2.R, palette.Orb2.G, palette.Orb2.B), 0.0),
                new(Color.FromArgb(0x40, palette.Orb2.R, palette.Orb2.G, palette.Orb2.B), 0.55),
                new(Color.FromArgb(0x00, palette.Orb2.R, palette.Orb2.G, palette.Orb2.B), 1.0)
            })
            {
                Center = new Point(0.84, 0.84),
                GradientOrigin = new Point(0.84, 0.84),
                RadiusX = 0.74,
                RadiusY = 0.78
            };
            orb2Brush.Freeze();
            previewGrid.Children.Add(new Rectangle
            {
                RadiusX = innerRadius,
                RadiusY = innerRadius,
                Fill = orb2Brush,
                IsHitTestVisible = false
            });
        }
        else
        {
            // Minimalist brushed glass/obsidian specular reflection
            byte sheenTop = styleKey == ThemeService.StyleObsidian ? (byte)0x18 : (byte)0x32;
            var glassSheen = new LinearGradientBrush(
                Color.FromArgb(sheenTop, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x04, 0xFF, 0xFF, 0xFF),
                new Point(0, 0),
                new Point(1, 1));
            glassSheen.Freeze();
            previewGrid.Children.Add(new Rectangle
            {
                RadiusX = innerRadius,
                RadiusY = innerRadius,
                Fill = glassSheen,
                IsHitTestVisible = false
            });
        }

        // Subtle miniature frosted glass UI bar inside the wallpaper card (macOS Settings preview cue!)
        bool lightCard = !isDark && styleKey == ThemeService.StylePureGlass;
        var miniPill = new Border
        {
            Height = 14,
            CornerRadius = new CornerRadius(7),
            Margin = new Thickness(12, 0, 12, 10),
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = new SolidColorBrush(lightCard ? Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(lightCard ? Color.FromArgb(0x55, 0x00, 0x00, 0x00) : Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0.6),
            IsHitTestVisible = false,
            Child = new Border
            {
                Width = 22,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(3, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(0xD8, accentCol.R, accentCol.G, accentCol.B))
            }
        };
        previewGrid.Children.Add(miniPill);

        // Top glass reflection
        var topSheen = new LinearGradientBrush(
            Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF),
            Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
            new Point(0, 0),
            new Point(0, 0.50));
        topSheen.Freeze();
        previewGrid.Children.Add(new Rectangle
        {
            RadiusX = innerRadius,
            RadiusY = innerRadius,
            Fill = topSheen,
            IsHitTestVisible = false
        });

        if (selected)
        {
            var checkBadge = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(accentCol),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 6, 6, 0),
                Child = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M 3,7.5 L 6,10.5 L 11.5,4.5"),
                    Stroke = Brushes.White,
                    StrokeThickness = 1.85,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Stretch = Stretch.Uniform,
                    Width = 9.5,
                    Height = 9.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            previewGrid.Children.Add(checkBadge);
        }

        var cardBorder = new Border
        {
            Height = cardHeight,
            CornerRadius = new CornerRadius(15),
            BorderThickness = new Thickness(selected ? 2.0 : 0.9),
            BorderBrush = selected
                ? new SolidColorBrush(Color.FromArgb(0xF5, accentCol.R, accentCol.G, accentCol.B))
                : new SolidColorBrush(lightCard ? Color.FromArgb(0x24, 0x00, 0x00, 0x00) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            Child = previewGrid
        };

        var caption = new TextBlock
        {
            Text = label,
            FontFamily = (FontFamily)Application.Current.Resources["AerisTextFont"],
            FontSize = 11.5,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Medium,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 2),
            Foreground = (Brush)Application.Current.Resources[selected ? "PrimaryTextBrush" : "SecondaryTextBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var wrapper = new StackPanel
        {
            Margin = new Thickness(5, 0, 5, 10),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent
        };
        wrapper.Children.Add(cardBorder);
        wrapper.Children.Add(caption);
        wrapper.MouseLeftButtonUp += (_, _) => onClick();
        SpringInteraction.AttachPressScale(wrapper, 0.95);
        return wrapper;
    }

    private static Grid CreateAccentDot(Color fill, bool selected, string tooltip, Action onClick)
    {
        var container = new Grid
        {
            Width = 26,
            Height = 26,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            Background = Brushes.Transparent
        };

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

        if (selected)
        {
            container.Children.Add(new Ellipse
            {
                Width = 26,
                Height = 26,
                Stroke = new SolidColorBrush(Color.FromArgb(0xD8, fill.R, fill.G, fill.B)),
                StrokeThickness = 1.6,
                IsHitTestVisible = false
            });
        }

        container.Children.Add(new Ellipse
        {
            Width = selected ? 20 : 22,
            Height = selected ? 20 : 22,
            Fill = fillGrad,
            Stroke = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 0.7
        });

        if (selected)
        {
            container.Children.Add(new Ellipse
            {
                Width = 6.5,
                Height = 6.5,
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

    private void ApplyThemeChoice(AppThemePreference pref)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.Theme = pref;
        _manager.SaveSettings();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
        UpdateThemeButtons(pref);
        UpdateGlassLookPreview(_manager.Settings);
        BuildAppearanceSelectors(_manager.Settings, Loc.Current);
    }

    private void OnThemeSystemClick(object sender, RoutedEventArgs e) => ApplyThemeChoice(AppThemePreference.System);
    private void OnThemeDarkClick(object sender, RoutedEventArgs e) => ApplyThemeChoice(AppThemePreference.Dark);
    private void OnThemeLightClick(object sender, RoutedEventArgs e) => ApplyThemeChoice(AppThemePreference.Light);

    private void OnAnimatedBgToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.AnimatedBackground = ToggleAnimatedBg.IsChecked == true;
        _manager.SaveSettings();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnTransparencyToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        bool enabled = ToggleTransparency.IsChecked == true;
        _manager.Settings.EnableTransparency = enabled;
        BlurRowWrap.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        _manager.SaveSettings();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
        UpdateThemeButtons(_manager.Settings.Theme);
        UpdateGlassToneButtons(_manager.Settings.GlassTone);
        UpdateGlassLookPreview(_manager.Settings);
        BuildAppearanceSelectors(_manager.Settings, Loc.Current);
    }

    private void ApplyGlassToneChoice(string tone)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.GlassTone = tone;
        _manager.SaveSettings();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
        UpdateGlassToneButtons(tone);
        UpdateGlassLookPreview(_manager.Settings);
        UpdateThemeButtons(_manager.Settings.Theme);
        BuildAppearanceSelectors(_manager.Settings, Loc.Current);
    }

    private void ApplyGlassLookChoice(string look)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.GlassLook = look;
        _manager.SaveSettings();
        UpdateGlassLookPreview(_manager.Settings);
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnGlassLookClearClick(object sender, MouseButtonEventArgs e) => ApplyGlassLookChoice("clear");
    private void OnGlassLookTintedClick(object sender, MouseButtonEventArgs e) => ApplyGlassLookChoice("tinted");

    private void OnGlassToneAutoClick(object sender, RoutedEventArgs e) => ApplyGlassToneChoice("auto");
    private void OnGlassToneDarkClick(object sender, RoutedEventArgs e) => ApplyGlassToneChoice("dark");
    private void OnGlassToneLightClick(object sender, RoutedEventArgs e) => ApplyGlassToneChoice("light");

    private void OnBlurChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ValGlassOpacity is not null)
            ValGlassOpacity.Text = $"{(int)Math.Round(e.NewValue * 100)}%";
        if (_isLoading || _manager is null) return;
        var s = _manager.Settings;
        s.GlassOpacity = Math.Clamp(e.NewValue, 0.0, 1.0);
        s.BlurIntensity = 1.0 - s.GlassOpacity;

        UpdateGlassLookPreview(s);
        ThemeService.UpdateWindowOpacityOnly(
            s.Theme, s.EnableTransparency, s.GlassOpacity,
            s.BackgroundTintHex, s.AccentColorHex, s.BackgroundStyle, s.GlassTone, s.GlassLook);
        OpacityChanged?.Invoke(this, EventArgs.Empty);

        _blurSaveDebounce.Stop();
        _blurSaveDebounce.Start();
    }

    private void OnReduceMotionToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _manager is null) return;
        _manager.Settings.ReduceMotion = ToggleReduceMotion.IsChecked == true;
        SpringScheduler.ReduceMotionOverride = _manager.Settings.ReduceMotion;
        _manager.SaveSettings();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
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
        OpenFolder(_manager.AssetManager.EnsureCustomAssetsDirectory());
    }

    private void OnOpenCustomIconsClick(object sender, RoutedEventArgs e)
    {
        if (_manager is null) return;
        OpenFolder(_manager.AssetManager.EnsureCustomIconsDirectory());
    }

    private static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); }
        catch { }
    }
}

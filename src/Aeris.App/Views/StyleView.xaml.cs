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

    private readonly DispatcherTimer _blurSaveDebounce;
    private AirPodsManager? _manager;
    private bool _isLoading;

    public event EventHandler? BackRequested;
    public event EventHandler? AppearanceChanged;

    public StyleView()
    {
        InitializeComponent();
        SpringInteraction.AttachPressScale(BackButton, 0.96);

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

            BackLabel.Text = loc.Back;
            TitleLabel.Text = loc.StyleTitle;
            HdrStyleBg.Text = loc.SectionStyleBg;
            HdrStyleGlass.Text = loc.SectionStyleGlass;
            HdrStyleAssets.Text = loc.SectionStyleAssets;

            LblTheme.Text = loc.ThemeLabel;
            BtnThemeSys.Content = loc.ThemeSystem;
            BtnThemeDark.Content = loc.ThemeDark;
            BtnThemeLight.Content = loc.ThemeLight;

            LblAnimatedBg.Text = loc.AnimatedBackgroundLabel;
            LblBgStyle.Text = loc.BackgroundStyleLabel;
            LblAccentColor.Text = loc.AccentColorLabel;

            LblTransparency.Text = loc.TransparencyLabel;
            LblBlur.Text = loc.BlurIntensityLabel;
            LblReduceMotion.Text = loc.ReduceMotionLabel;

            LblModelOverride.Text = loc.ModelOverrideLabel;
            LblColorOverride.Text = loc.ColorOverrideLabel;
            BtnCustomAssets.Content = loc.OpenCustomAssets;
            BtnCustomIcons.Content = loc.OpenCustomIcons;

            ToggleAnimatedBg.IsChecked = s.AnimatedBackground;
            ToggleTransparency.IsChecked = s.EnableTransparency;
            SliderBlur.Value = s.BlurIntensity;
            ToggleReduceMotion.IsChecked = s.ReduceMotion;

            UpdateThemeButtons(s.Theme);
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
        var primary = (Brush)Application.Current.Resources["PrimaryTextBrush"];
        var secondary = (Brush)Application.Current.Resources["SecondaryTextBrush"];

        void StyleBtn(Button b, bool isActive)
        {
            b.Background = isActive ? accent : Brushes.Transparent;
            b.Foreground = isActive ? Brushes.White : secondary;
            b.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal;
        }

        StyleBtn(BtnThemeSys, active == AppThemePreference.System);
        StyleBtn(BtnThemeDark, active == AppThemePreference.Dark);
        StyleBtn(BtnThemeLight, active == AppThemePreference.Light);
        _ = primary;
    }

    private void BuildAppearanceSelectors(AppSettings s, Loc loc)
    {
        bool isDark = ThemeService.ResolveIsDark(s.Theme);
        string activeStyle = string.IsNullOrWhiteSpace(s.BackgroundStyle)
            ? ThemeService.StyleAuroraBlue
            : s.BackgroundStyle.Trim().ToLowerInvariant();
        string curAccent = string.IsNullOrWhiteSpace(s.AccentColorHex) ? "#0A84FF" : s.AccentColorHex;
        Color accentCol = ThemeService.TryParseHexColor(curAccent, out Color ac) ? ac : Color.FromRgb(0x0A, 0x84, 0xFF);

        // 1. Curated Studio Aura Preview Tiles (every inner Rectangle uses RadiusX/Y=10 so corners NEVER poke out!)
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
                AppearanceChanged?.Invoke(this, EventArgs.Empty);
                BuildAppearanceSelectors(_manager.Settings, Loc.Current);
                UpdateThemeButtons(_manager.Settings.Theme);
            });
            BgStyleGrid.Children.Add(tile);
        }

        // 2. macOS System Settings-style Minimal Accent Dots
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
                AppearanceChanged?.Invoke(this, EventArgs.Empty);
                BuildAppearanceSelectors(_manager.Settings, Loc.Current);
                UpdateThemeButtons(_manager.Settings.Theme);
            });
            AccentSwatchesPanel.Children.Add(dot);
        }
    }

    private static StackPanel CreateStylePreviewTile(AuraPalette palette, Color accentCol, string label, bool selected, Action onClick)
    {
        const double innerRadius = 9.5;
        var previewGrid = new Grid();

        // Rounded base studio gradient (using Rectangle with RadiusX/RadiusY guarantees crisp WPF rounded clipping!)
        var baseGrad = new LinearGradientBrush(
            palette.BaseTop,
            palette.BaseBot,
            new Point(0, 0),
            new Point(1, 1));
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
                new(Color.FromArgb(0xDC, palette.Orb1.R, palette.Orb1.G, palette.Orb1.B), 0.0),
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
            previewGrid.Children.Add(new Rectangle
            {
                RadiusX = innerRadius,
                RadiusY = innerRadius,
                Fill = orb1Brush,
                IsHitTestVisible = false
            });

            var orb2Brush = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0xBC, palette.Orb2.R, palette.Orb2.G, palette.Orb2.B), 0.0),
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
            var glassSheen = new LinearGradientBrush(
                Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF),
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

        // Subtle glass top reflection
        var topSheen = new LinearGradientBrush(
            Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF),
            Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
            new Point(0, 0),
            new Point(0, 0.55));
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
            Height = 46,
            CornerRadius = new CornerRadius(11),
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

        container.Children.Add(new Ellipse
        {
            Width = 20,
            Height = 20,
            Fill = fillGrad,
            Stroke = new SolidColorBrush(Color.FromArgb(selected ? (byte)0x55 : (byte)0x28, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 0.8
        });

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
        _manager.Settings.EnableTransparency = ToggleTransparency.IsChecked == true;
        _manager.SaveSettings();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnBlurChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading || _manager is null) return;
        var s = _manager.Settings;
        s.BlurIntensity = e.NewValue;

        // Lightweight opacity-only brush update (zero DWM P/Invoke, zero disk I/O during drag!)
        ThemeService.UpdateWindowOpacityOnly(
            s.Theme, s.EnableTransparency, s.BlurIntensity,
            s.BackgroundTintHex, s.AccentColorHex, s.BackgroundStyle);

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

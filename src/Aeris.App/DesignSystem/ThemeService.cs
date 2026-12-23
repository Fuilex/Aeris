using System.Windows;
using System.Windows.Media;
using Aeris.Core.Models;
using Aeris.Windows.Services;

namespace Aeris.App.DesignSystem;

public sealed record AuraPalette(
    Color BaseTop,
    Color BaseMid,
    Color BaseBot,
    Color Orb1,
    Color Orb2,
    bool ShowOrbs);

public static class ThemeService
{
    public const string StylePureGlass = "pure-glass";
    public const string StyleAuroraBlue = "aurora-blue";
    public const string StyleNorthern = "northern";
    public const string StyleTwilight = "twilight";
    public const string StyleEmber = "ember";
    public const string StyleObsidian = "obsidian";

    public const string AccentBlueHex = "#0A84FF";
    public const string AccentWhiteHex = "#FFFFFF";

    public static bool IsWhiteAccent(string? hex)
    {
        if (!TryParseHexColor(hex, out Color c)) return false;
        int max = Math.Max(c.R, Math.Max(c.G, c.B));
        int min = Math.Min(c.R, Math.Min(c.G, c.B));
        return max >= 232 && (max - min) <= 18;
    }

    public static Color ResolveEffectiveAccentColor(string? accentColorHex, bool isDark)
    {
        if (IsWhiteAccent(accentColorHex))
            return isDark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x1C, 0x1C, 0x1E);

        if (TryParseHexColor(accentColorHex, out Color parsed))
            return parsed;

        return isDark ? Color.FromRgb(0x0A, 0x84, 0xFF) : Color.FromRgb(0x00, 0x7A, 0xFF);
    }

    public static Color GetContrastingOnAccentColor(Color accent)
    {
        double lum = (0.2126 * accent.R + 0.7152 * accent.G + 0.0722 * accent.B) / 255.0;
        return lum > 0.58 ? Color.FromRgb(0x11, 0x12, 0x16) : Colors.White;
    }

    public static bool ResolveIsDark(AppThemePreference preference) => preference switch
    {
        AppThemePreference.Light => false,
        AppThemePreference.Dark => true,
        _ => !SystemAppearanceReader.IsSystemLightTheme()
    };

    public static AuraPalette GetAuraPalette(string? backgroundStyle, string? accentColorHex, bool isDark)
    {
        string style = string.IsNullOrWhiteSpace(backgroundStyle)
            ? StyleObsidian
            : backgroundStyle.Trim().ToLowerInvariant();
        Color accent = TryParseHexColor(accentColorHex, out Color parsedAccent)
            ? parsedAccent
            : (isDark ? Color.FromRgb(0x0A, 0x84, 0xFF) : Color.FromRgb(0x00, 0x7A, 0xFF));

        return style switch
        {
            // Pure Sapphire Blue (deep cobalt + electric blue, zero green/teal)
            StyleAuroraBlue => new AuraPalette(
                Color.FromRgb(0x06, 0x0E, 0x20),
                Color.FromRgb(0x09, 0x15, 0x2E),
                Color.FromRgb(0x05, 0x0A, 0x17),
                Color.FromRgb(0x0A, 0x84, 0xFF),
                Color.FromRgb(0x25, 0x63, 0xEB),
                ShowOrbs: true),

            // Ocean: crisp icy sky-azure & deep ocean blue (no muddy green)
            StyleNorthern => new AuraPalette(
                Color.FromRgb(0x06, 0x14, 0x1E),
                Color.FromRgb(0x08, 0x1B, 0x28),
                Color.FromRgb(0x04, 0x0E, 0x16),
                Color.FromRgb(0x38, 0xBD, 0xF8),
                Color.FromRgb(0x02, 0x84, 0xC7),
                ShowOrbs: true),

            // Midnight: Apple Pro deep space indigo & soft amethyst
            StyleTwilight => new AuraPalette(
                Color.FromRgb(0x0F, 0x0C, 0x1E),
                Color.FromRgb(0x14, 0x10, 0x29),
                Color.FromRgb(0x0A, 0x08, 0x15),
                Color.FromRgb(0x63, 0x66, 0xF1),
                Color.FromRgb(0xA8, 0x55, 0xF7),
                ShowOrbs: true),

            // Rose: refined studio titanium rose & berry-magenta (no muddy orange-brown)
            StyleEmber => new AuraPalette(
                Color.FromRgb(0x19, 0x0C, 0x14),
                Color.FromRgb(0x21, 0x10, 0x1A),
                Color.FromRgb(0x11, 0x08, 0x0E),
                Color.FromRgb(0xFB, 0x71, 0x85),
                Color.FromRgb(0xDB, 0x27, 0x77),
                ShowOrbs: true),

            // Obsidian: pure OLED jet black with ultra-clean silver minimalism
            StyleObsidian => new AuraPalette(
                Color.FromRgb(0x08, 0x09, 0x0C),
                Color.FromRgb(0x0A, 0x0B, 0x0F),
                Color.FromRgb(0x05, 0x06, 0x08),
                Color.FromRgb(0x64, 0x74, 0x8B),
                Color.FromRgb(0x33, 0x41, 0x55),
                ShowOrbs: false),

            // Default: Glass (clean neutral Apple graphite in Dark, crisp alabaster in Light)
            _ => new AuraPalette(
                Color.FromRgb(0x16, 0x17, 0x1C),
                Color.FromRgb(0x19, 0x1A, 0x20),
                Color.FromRgb(0x13, 0x14, 0x19),
                accent,
                accent,
                ShowOrbs: false)
        };
    }

    public static bool ResolveGlassLookIsClear(string? glassLook) =>
        !string.Equals((glassLook ?? "clear").Trim(), "tinted", StringComparison.OrdinalIgnoreCase);

    public static void UpdateWindowOpacityOnly(
        AppThemePreference preference,
        bool enableTransparency,
        double glassTransparency,
        string? backgroundTintHex,
        string? accentColorHex,
        string? backgroundStyle,
        string? glassLook = null)
    {
        bool isDark = ResolveIsDark(preference);
        bool isClear = ResolveGlassLookIsClear(glassLook);
        bool systemTrans = SystemAppearanceReader.IsSystemTransparencyEnabled();
        bool useAcrylic = enableTransparency && systemTrans;
        var res = Application.Current.Resources;
        var palette = GetAuraPalette(backgroundStyle, accentColorHex, isDark);
        bool hasExplicitStyle = !string.IsNullOrWhiteSpace(backgroundStyle);
        bool hasCustomBg = !hasExplicitStyle && TryParseHexColor(backgroundTintHex, out Color customBg);
        if (!hasCustomBg) customBg = palette.BaseMid;

        double density = 1.0 - Math.Clamp(glassTransparency, 0.0, 1.0);

        if (isDark)
        {
            byte darkTop = useAcrylic ? (byte)(isClear ? Math.Clamp(6 + density * 48, 6, 62) : Math.Clamp(70 + density * 145, 70, 220)) : (byte)255;
            byte darkMid = useAcrylic ? (byte)(isClear ? Math.Clamp(10 + density * 52, 10, 68) : Math.Clamp(82 + density * 146, 82, 228)) : (byte)255;
            byte darkBot = useAcrylic ? (byte)(isClear ? Math.Clamp(14 + density * 56, 14, 74) : Math.Clamp(94 + density * 146, 94, 236)) : (byte)255;
            Color bgTop = hasCustomBg ? ShiftBrightness(customBg, +0.04) : palette.BaseTop;
            Color bgMid = hasCustomBg ? customBg : palette.BaseMid;
            Color bgBot = hasCustomBg ? ShiftBrightness(customBg, -0.06) : palette.BaseBot;
            var tint = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(darkTop, bgTop.R, bgTop.G, bgTop.B), 0.0),
                    new(Color.FromArgb(darkMid, bgMid.R, bgMid.G, bgMid.B), 0.48),
                    new(Color.FromArgb(darkBot, bgBot.R, bgBot.G, bgBot.B), 1.0)
                },
                new Point(0, 0), new Point(0, 1));
            tint.Freeze();
            res["WindowTintBrush"] = tint;
        }
        else
        {
            byte lightTop = useAcrylic ? (byte)(isClear ? Math.Clamp(12 + density * 58, 12, 76) : Math.Clamp(115 + density * 116, 115, 232)) : (byte)255;
            byte lightBot = useAcrylic ? (byte)(isClear ? Math.Clamp(18 + density * 64, 18, 86) : Math.Clamp(132 + density * 110, 132, 240)) : (byte)255;
            Color lTop = palette.ShowOrbs ? BlendLightTint(palette.Orb1, 0.92) : Color.FromRgb(0xF6, 0xF7, 0xFA);
            Color lBot = palette.ShowOrbs ? BlendLightTint(palette.Orb2, 0.90) : Color.FromRgb(0xEE, 0xF0, 0xF5);
            var tint = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(lightTop, lTop.R, lTop.G, lTop.B), 0.0),
                    new(Color.FromArgb(lightBot, lBot.R, lBot.G, lBot.B), 1.0)
                },
                new Point(0, 0), new Point(0, 1));
            tint.Freeze();
            res["WindowTintBrush"] = tint;
        }

        UpdateScrollEdgeBrushes(res, isDark, useAcrylic, isClear, palette, hasCustomBg, customBg);
    }

    public static void Apply(
        AppThemePreference preference,
        bool enableTransparency,
        double glassTransparency = 0.65,
        string? backgroundTintHex = null,
        string? accentColorHex = null,
        string? backgroundStyle = null,
        string? glassLook = null)
    {
        bool isDark = ResolveIsDark(preference);
        bool isClear = ResolveGlassLookIsClear(glassLook);
        bool systemTrans = SystemAppearanceReader.IsSystemTransparencyEnabled();
        bool useAcrylic = enableTransparency && systemTrans;

        var res = Application.Current.Resources;

        var palette = GetAuraPalette(backgroundStyle, accentColorHex, isDark);
        bool hasExplicitStyle = !string.IsNullOrWhiteSpace(backgroundStyle);
        bool hasCustomBg = !hasExplicitStyle && TryParseHexColor(backgroundTintHex, out Color customBg);
        if (!hasCustomBg) customBg = palette.BaseMid;

        Color accent = ResolveEffectiveAccentColor(accentColorHex, isDark);
        Color onAccent = GetContrastingOnAccentColor(accent);
        bool isMonochromeWhite = IsWhiteAccent(accentColorHex);
        Color accentLight = isMonochromeWhite
            ? (isDark ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x2E, 0x2E, 0x32))
            : ShiftBrightness(accent, +0.22);
        Color accentHover = isMonochromeWhite
            ? (isDark ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x2C, 0x2C, 0x2E))
            : ShiftBrightness(accent, +0.14);
        Color accentDark = isMonochromeWhite
            ? (isDark ? Color.FromRgb(0xE2, 0xE3, 0xE8) : Color.FromRgb(0x14, 0x14, 0x16))
            : ShiftBrightness(accent, -0.18);

        double density = 1.0 - Math.Clamp(glassTransparency, 0.0, 1.0);
        byte darkTop = useAcrylic ? (byte)(isClear ? Math.Clamp(6 + density * 48, 6, 62) : Math.Clamp(70 + density * 145, 70, 220)) : (byte)255;
        byte darkMid = useAcrylic ? (byte)(isClear ? Math.Clamp(10 + density * 52, 10, 68) : Math.Clamp(82 + density * 146, 82, 228)) : (byte)255;
        byte darkBot = useAcrylic ? (byte)(isClear ? Math.Clamp(14 + density * 56, 14, 74) : Math.Clamp(94 + density * 146, 94, 236)) : (byte)255;

        byte lightTop = useAcrylic ? (byte)(isClear ? Math.Clamp(12 + density * 58, 12, 76) : Math.Clamp(115 + density * 116, 115, 232)) : (byte)255;
        byte lightBot = useAcrylic ? (byte)(isClear ? Math.Clamp(18 + density * 64, 18, 86) : Math.Clamp(132 + density * 110, 132, 240)) : (byte)255;

        if (isDark)
        {
            SetBrush(res, "AccentBrush", accent);
            SetBrush(res, "AccentHoverBrush", accentHover);
            SetBrush(res, "ToggleOnBrush", Color.FromRgb(0x30, 0xD1, 0x58));
            SetBrush(res, "BatteryGreenBrush", Color.FromRgb(0x30, 0xD1, 0x58));
            SetBrush(res, "BatteryAmberBrush", Color.FromRgb(0xFF, 0x9F, 0x0A));
            SetBrush(res, "BatteryRedBrush", Color.FromRgb(0xFF, 0x45, 0x3A));

            Color bgTop = hasCustomBg ? ShiftBrightness(customBg, +0.04) : palette.BaseTop;
            Color bgMid = hasCustomBg ? customBg : palette.BaseMid;
            Color bgBot = hasCustomBg ? ShiftBrightness(customBg, -0.06) : palette.BaseBot;

            var windowTint = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(darkTop, bgTop.R, bgTop.G, bgTop.B), 0.0),
                    new(Color.FromArgb(darkMid, bgMid.R, bgMid.G, bgMid.B), 0.48),
                    new(Color.FromArgb(darkBot, bgBot.R, bgBot.G, bgBot.B), 1.0)
                },
                new Point(0, 0), new Point(0, 1));
            windowTint.Freeze();
            res["WindowTintBrush"] = windowTint;

            var sheen = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(useAcrylic ? (byte)0x22 : (byte)0x12, 0xFF, 0xFF, 0xFF), 0.0),
                    new(Color.FromArgb(useAcrylic ? (byte)0x09 : (byte)0x05, 0xFF, 0xFF, 0xFF), 0.24),
                    new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.60)
                },
                new Point(0, 0), new Point(0, 1));
            sheen.Freeze();
            res["TopGlassSheenBrush"] = sheen;

            SetBrush(res, "SurfaceBrush", useAcrylic ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromRgb(0x23, 0x23, 0x28));
            SetBrush(res, "PopupMenuBrush", Color.FromArgb(0xF2, 0x1A, 0x1B, 0x22));
            SetBrush(res, "SurfaceElevatedBrush", Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "SurfaceMutedBrush", Color.FromArgb(0x13, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "RingPlateBrush", Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "ControlHoverBrush", Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "ControlPressedBrush", Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "PrimaryTextBrush", Color.FromRgb(0xF5, 0xF5, 0xF7));
            SetBrush(res, "SecondaryTextBrush", Color.FromRgb(0xA4, 0xA4, 0xAC));
            SetBrush(res, "TertiaryTextBrush", Color.FromRgb(0x74, 0x74, 0x7C));
            SetBrush(res, "DividerBrush", Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "RingTrackBrush", Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "VolumeTrackBrush", Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            var volFill = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF), 0.0),
                    new(Color.FromArgb(0xE8, 0xEA, 0xEE, 0xF5), 1.0)
                },
                new Point(0, 0), new Point(0, 1));
            volFill.Freeze();
            res["VolumeFillBrush"] = volFill;
            SetBrush(res, "VolumeIconBrush", Color.FromRgb(0x1A, 0x1A, 0x1E));
            SetBrush(res, "VolumeIconEmptyBrush", Color.FromArgb(0xE2, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "ModeTrackBrush", useAcrylic ? Color.FromArgb(0x46, 0x08, 0x09, 0x0D) : Color.FromRgb(0x2A, 0x2A, 0x2F));
            SetBrush(res, "ModeInactiveIconBrush", Color.FromArgb(0xEE, 0xF5, 0xF5, 0xF7));
            SetBrush(res, "ModeActiveIconBrush", onAccent);
            SetBrush(res, "HeroGlowBrush", Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "ButtonPrimaryBrush", accent);
            SetBrush(res, "ButtonPrimaryTextBrush", onAccent);

            res["WindowRimBrush"] = MakeVerticalRim(0x48, 0x14, 0x0C, 0x22, Colors.White);
            res["GlassRimBrush"] = MakeVerticalRim(0x40, 0x12, 0x10, 0x20, Colors.White);
            res["ModeTrackRimBrush"] = MakeVerticalRim(0x58, 0x16, 0x14, 0x32, Colors.White);
        }
        else
        {
            SetBrush(res, "AccentBrush", accent);
            SetBrush(res, "AccentHoverBrush", accentHover);
            SetBrush(res, "ToggleOnBrush", Color.FromRgb(0x34, 0xC7, 0x59));
            SetBrush(res, "BatteryGreenBrush", Color.FromRgb(0x34, 0xC7, 0x59));
            SetBrush(res, "BatteryAmberBrush", Color.FromRgb(0xFF, 0x95, 0x00));
            SetBrush(res, "BatteryRedBrush", Color.FromRgb(0xFF, 0x3B, 0x30));

            Color lTop = palette.ShowOrbs ? BlendLightTint(palette.Orb1, 0.92) : Color.FromRgb(0xF6, 0xF6, 0xFA);
            Color lBot = palette.ShowOrbs ? BlendLightTint(palette.Orb2, 0.90) : Color.FromRgb(0xEE, 0xEF, 0xF4);

            var windowTint = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(lightTop, lTop.R, lTop.G, lTop.B), 0.0),
                    new(Color.FromArgb(lightBot, lBot.R, lBot.G, lBot.B), 1.0)
                },
                new Point(0, 0), new Point(0, 1));
            windowTint.Freeze();
            res["WindowTintBrush"] = windowTint;

            var sheen = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF), 0.0),
                    new(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), 0.28),
                    new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.62)
                },
                new Point(0, 0), new Point(0, 1));
            sheen.Freeze();
            res["TopGlassSheenBrush"] = sheen;

            SetBrush(res, "SurfaceBrush", useAcrylic ? Color.FromArgb(0x9C, 0xFF, 0xFF, 0xFF) : Colors.White);
            SetBrush(res, "PopupMenuBrush", Color.FromArgb(0xF5, 0xF7, 0xF8, 0xFC));
            SetBrush(res, "SurfaceElevatedBrush", Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "SurfaceMutedBrush", Color.FromArgb(0x10, 0x00, 0x00, 0x00));
            SetBrush(res, "RingPlateBrush", Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "ControlHoverBrush", Color.FromArgb(0x18, 0x00, 0x00, 0x00));
            SetBrush(res, "ControlPressedBrush", Color.FromArgb(0x24, 0x00, 0x00, 0x00));
            SetBrush(res, "PrimaryTextBrush", Color.FromRgb(0x1D, 0x1D, 0x1F));
            SetBrush(res, "SecondaryTextBrush", Color.FromRgb(0x6E, 0x6E, 0x73));
            SetBrush(res, "TertiaryTextBrush", Color.FromRgb(0x8E, 0x8E, 0x93));
            SetBrush(res, "DividerBrush", Color.FromArgb(0x12, 0x00, 0x00, 0x00));
            SetBrush(res, "RingTrackBrush", Color.FromArgb(0x16, 0x00, 0x00, 0x00));
            SetBrush(res, "VolumeTrackBrush", Color.FromArgb(0x16, 0x00, 0x00, 0x00));
            var volFill = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 0.0),
                    new(Color.FromArgb(0xF5, 0xF5, 0xF7, 0xFA), 1.0)
                },
                new Point(0, 0), new Point(0, 1));
            volFill.Freeze();
            res["VolumeFillBrush"] = volFill;
            SetBrush(res, "VolumeIconBrush", Color.FromRgb(0x1D, 0x1D, 0x1F));
            SetBrush(res, "VolumeIconEmptyBrush", Color.FromRgb(0x6E, 0x6E, 0x73));
            SetBrush(res, "ModeTrackBrush", useAcrylic ? Color.FromArgb(0x88, 0xE4, 0xE6, 0xEE) : Color.FromRgb(0xE8, 0xE8, 0xEE));
            SetBrush(res, "ModeInactiveIconBrush", Color.FromRgb(0x1D, 0x1D, 0x1F));
            SetBrush(res, "ModeActiveIconBrush", onAccent);
            SetBrush(res, "HeroGlowBrush", Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "ButtonPrimaryBrush", accent);
            SetBrush(res, "ButtonPrimaryTextBrush", onAccent);

            res["WindowRimBrush"] = MakeVerticalRim(0xCC, 0x55, 0x33, 0x55, Colors.White);
            res["GlassRimBrush"] = MakeVerticalRim(0xCC, 0x42, 0x24, 0x48, Colors.White);
            res["ModeTrackRimBrush"] = MakeVerticalRim(0xDD, 0x48, 0x28, 0x58, Colors.White);
        }

        var activePill = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(accentLight, 0.0),
                new(accent, 0.52),
                new(accentDark, 1.0)
            },
            new Point(0, 0), new Point(0, 1));
        activePill.Freeze();
        res["ActivePillBrush"] = activePill;

        res["ActivePillRimBrush"] = MakeVerticalRim(0x9A, 0x2E, 0x22, 0x44, Colors.White);

        UpdateScrollEdgeBrushes(res, isDark, useAcrylic, isClear, palette, hasCustomBg, customBg);
    }

    private static void UpdateScrollEdgeBrushes(
        ResourceDictionary res,
        bool isDark,
        bool useAcrylic,
        bool isClear,
        AuraPalette palette,
        bool hasCustomBg,
        Color customBg)
    {
        Color topRgb = isDark
            ? (hasCustomBg ? ShiftBrightness(customBg, -0.08) : palette.BaseTop)
            : (palette.ShowOrbs ? BlendLightTint(palette.Orb1, 0.94) : Color.FromRgb(0xF6, 0xF7, 0xFA));
        Color botRgb = isDark
            ? (hasCustomBg ? ShiftBrightness(customBg, -0.10) : palette.BaseBot)
            : (palette.ShowOrbs ? BlendLightTint(palette.Orb2, 0.92) : Color.FromRgb(0xEE, 0xF0, 0xF5));

        // Attenuate scrims on transparent Liquid Glass & animated auras so OpacityMask does the work
        // without creating opaque stripes; deepen on solid Obsidian/Light for rich iOS 26 edge depth.
        double topScale = useAcrylic
            ? (isClear ? 0.36 : 0.62)
            : (palette.ShowOrbs ? 0.56 : 0.94);
        double botScale = useAcrylic
            ? (isClear ? 0.28 : 0.52)
            : (palette.ShowOrbs ? 0.46 : 0.88);

        var topBrush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb((byte)Math.Round(255 * topScale), topRgb.R, topRgb.G, topRgb.B), 0.0),
                new(Color.FromArgb((byte)Math.Round(255 * topScale * 0.72), topRgb.R, topRgb.G, topRgb.B), 0.46),
                new(Color.FromArgb((byte)Math.Round(255 * topScale * 0.24), topRgb.R, topRgb.G, topRgb.B), 0.78),
                new(Color.FromArgb(0, topRgb.R, topRgb.G, topRgb.B), 1.0)
            },
            new Point(0, 0), new Point(0, 1));
        topBrush.Freeze();
        res["ScrollEdgeTopBrush"] = topBrush;

        var botBrush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0, botRgb.R, botRgb.G, botRgb.B), 0.0),
                new(Color.FromArgb((byte)Math.Round(255 * botScale * 0.28), botRgb.R, botRgb.G, botRgb.B), 0.32),
                new(Color.FromArgb((byte)Math.Round(255 * botScale * 0.76), botRgb.R, botRgb.G, botRgb.B), 0.72),
                new(Color.FromArgb((byte)Math.Round(255 * botScale), botRgb.R, botRgb.G, botRgb.B), 1.0)
            },
            new Point(0, 0), new Point(0, 1));
        botBrush.Freeze();
        res["ScrollEdgeBottomBrush"] = botBrush;
    }

    public static bool TryParseHexColor(string? hex, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        string s = hex.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        if (s.Length != 7) return false;
        try
        {
            color = (Color)ColorConverter.ConvertFromString(s);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Color BlendColors(Color a, Color b, double ratioB)
    {
        double t = Math.Clamp(ratioB, 0.0, 1.0);
        double inv = 1.0 - t;
        return Color.FromRgb(
            (byte)Math.Clamp(a.R * inv + b.R * t, 0, 255),
            (byte)Math.Clamp(a.G * inv + b.G * t, 0, 255),
            (byte)Math.Clamp(a.B * inv + b.B * t, 0, 255));
    }

    private static Color ShiftBrightness(Color c, double delta)
    {
        if (delta >= 0)
        {
            return Color.FromRgb(
                (byte)Math.Clamp(c.R + (255 - c.R) * delta, 0, 255),
                (byte)Math.Clamp(c.G + (255 - c.G) * delta, 0, 255),
                (byte)Math.Clamp(c.B + (255 - c.B) * delta, 0, 255));
        }
        double factor = 1.0 + delta;
        return Color.FromRgb(
            (byte)Math.Clamp(c.R * factor, 0, 255),
            (byte)Math.Clamp(c.G * factor, 0, 255),
            (byte)Math.Clamp(c.B * factor, 0, 255));
    }

    private static Color BlendLightTint(Color tint, double whiteRatio)
    {
        double t = 1.0 - Math.Clamp(whiteRatio, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Clamp(248 * whiteRatio + tint.R * t, 0, 255),
            (byte)Math.Clamp(249 * whiteRatio + tint.G * t, 0, 255),
            (byte)Math.Clamp(252 * whiteRatio + tint.B * t, 0, 255));
    }

    private static void SetBrush(ResourceDictionary res, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        res[key] = brush;
    }

    private static LinearGradientBrush MakeVerticalRim(byte a0, byte a1, byte a2, byte a3, Color baseColor)
    {
        var brush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(a0, baseColor.R, baseColor.G, baseColor.B), 0.0),
                new(Color.FromArgb(a1, baseColor.R, baseColor.G, baseColor.B), 0.35),
                new(Color.FromArgb(a2, baseColor.R, baseColor.G, baseColor.B), 0.72),
                new(Color.FromArgb(a3, baseColor.R, baseColor.G, baseColor.B), 1.0)
            },
            new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }
}

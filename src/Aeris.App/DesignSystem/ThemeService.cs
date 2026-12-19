using System.Windows;
using System.Windows.Media;
using Aeris.Core.Models;
using Aeris.Windows.Services;

namespace Aeris.App.DesignSystem;

public static class ThemeService
{
    public static bool ResolveIsDark(AppThemePreference preference) => preference switch
    {
        AppThemePreference.Light => false,
        AppThemePreference.Dark => true,
        _ => !SystemAppearanceReader.IsSystemLightTheme()
    };

    public static void Apply(AppThemePreference preference, bool enableTransparency, double blurIntensity = 0.85)
    {
        bool isDark = ResolveIsDark(preference);
        bool systemTrans = SystemAppearanceReader.IsSystemTransparencyEnabled();
        bool useAcrylic = enableTransparency && systemTrans;

        var res = Application.Current.Resources;

        // Luminous translucent tint over Windows 11 Desktop Acrylic (DWMSBT_TRANSIENTWINDOW):
        // lets wallpaper color breathe softly like macOS Tahoe Control Center while keeping razor-sharp contrast.
        byte darkTop = useAcrylic ? (byte)Math.Clamp(72 + blurIntensity * 48, 72, 128) : (byte)255;
        byte darkMid = useAcrylic ? (byte)Math.Clamp(86 + blurIntensity * 50, 86, 144) : (byte)255;
        byte darkBot = useAcrylic ? (byte)Math.Clamp(102 + blurIntensity * 52, 102, 162) : (byte)255;

        byte lightTop = useAcrylic ? (byte)Math.Clamp(142 + blurIntensity * 54, 142, 204) : (byte)255;
        byte lightBot = useAcrylic ? (byte)Math.Clamp(168 + blurIntensity * 52, 168, 224) : (byte)255;

        if (isDark)
        {
            SetBrush(res, "AccentBrush", Color.FromRgb(0x0A, 0x84, 0xFF));
            SetBrush(res, "AccentHoverBrush", Color.FromRgb(0x34, 0x9F, 0xFF));
            SetBrush(res, "ToggleOnBrush", Color.FromRgb(0x30, 0xD1, 0x58));
            SetBrush(res, "BatteryGreenBrush", Color.FromRgb(0x30, 0xD1, 0x58));
            SetBrush(res, "BatteryAmberBrush", Color.FromRgb(0xFF, 0x9F, 0x0A));
            SetBrush(res, "BatteryRedBrush", Color.FromRgb(0xFF, 0x45, 0x3A));

            res["WindowTintBrush"] = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(darkTop, 0x13, 0x14, 0x1A), 0.0),
                    new(Color.FromArgb(darkMid, 0x16, 0x17, 0x1D), 0.48),
                    new(Color.FromArgb(darkBot, 0x11, 0x12, 0x17), 1.0)
                },
                new Point(0, 0), new Point(0, 1));

            res["TopGlassSheenBrush"] = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(useAcrylic ? (byte)0x24 : (byte)0x12, 0xFF, 0xFF, 0xFF), 0.0),
                    new(Color.FromArgb(useAcrylic ? (byte)0x0A : (byte)0x05, 0xFF, 0xFF, 0xFF), 0.24),
                    new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.60)
                },
                new Point(0, 0), new Point(0, 1));

            SetBrush(res, "SurfaceBrush", useAcrylic ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromRgb(0x23, 0x23, 0x28));
            SetBrush(res, "SurfaceElevatedBrush", Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "SurfaceMutedBrush", Color.FromArgb(0x13, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "RingPlateBrush", Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "ControlHoverBrush", Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "ControlPressedBrush", Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "PrimaryTextBrush", Color.FromRgb(0xF5, 0xF5, 0xF7));
            SetBrush(res, "SecondaryTextBrush", Color.FromRgb(0xA4, 0xA4, 0xAC));
            SetBrush(res, "TertiaryTextBrush", Color.FromRgb(0x74, 0x74, 0x7C));
            SetBrush(res, "DividerBrush", Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "RingTrackBrush", Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "VolumeTrackBrush", Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            res["VolumeFillBrush"] = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF), 0.0),
                    new(Color.FromArgb(0xE8, 0xEA, 0xEE, 0xF5), 1.0)
                },
                new Point(0, 0), new Point(0, 1));
            SetBrush(res, "VolumeIconBrush", Color.FromRgb(0x1A, 0x1A, 0x1E));
            SetBrush(res, "VolumeIconEmptyBrush", Color.FromArgb(0xE2, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "ModeTrackBrush", useAcrylic ? Color.FromArgb(0x46, 0x08, 0x09, 0x0D) : Color.FromRgb(0x2A, 0x2A, 0x2F));
            SetBrush(res, "ModeInactiveIconBrush", Color.FromArgb(0xEE, 0xF5, 0xF5, 0xF7));
            SetBrush(res, "ModeActiveIconBrush", Colors.White);
            SetBrush(res, "HeroGlowBrush", Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "ButtonPrimaryBrush", Color.FromRgb(0x0A, 0x84, 0xFF));
            SetBrush(res, "ButtonPrimaryTextBrush", Colors.White);

            res["WindowRimBrush"] = MakeVerticalRim(0x48, 0x14, 0x0C, 0x22, Colors.White);
            res["GlassRimBrush"] = MakeVerticalRim(0x40, 0x12, 0x10, 0x20, Colors.White);
            res["ModeTrackRimBrush"] = MakeVerticalRim(0x58, 0x16, 0x14, 0x32, Colors.White);
        }
        else
        {
            SetBrush(res, "AccentBrush", Color.FromRgb(0x00, 0x7A, 0xFF));
            SetBrush(res, "AccentHoverBrush", Color.FromRgb(0x1A, 0x88, 0xFF));
            SetBrush(res, "ToggleOnBrush", Color.FromRgb(0x34, 0xC7, 0x59));
            SetBrush(res, "BatteryGreenBrush", Color.FromRgb(0x34, 0xC7, 0x59));
            SetBrush(res, "BatteryAmberBrush", Color.FromRgb(0xFF, 0x95, 0x00));
            SetBrush(res, "BatteryRedBrush", Color.FromRgb(0xFF, 0x3B, 0x30));

            res["WindowTintBrush"] = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(lightTop, 0xF6, 0xF6, 0xFA), 0.0),
                    new(Color.FromArgb(lightBot, 0xEE, 0xEF, 0xF4), 1.0)
                },
                new Point(0, 0), new Point(0, 1));

            res["TopGlassSheenBrush"] = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF), 0.0),
                    new(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), 0.28),
                    new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.62)
                },
                new Point(0, 0), new Point(0, 1));

            SetBrush(res, "SurfaceBrush", useAcrylic ? Color.FromArgb(0x9C, 0xFF, 0xFF, 0xFF) : Colors.White);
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
            res["VolumeFillBrush"] = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 0.0),
                    new(Color.FromArgb(0xF5, 0xF5, 0xF7, 0xFA), 1.0)
                },
                new Point(0, 0), new Point(0, 1));
            SetBrush(res, "VolumeIconBrush", Color.FromRgb(0x1D, 0x1D, 0x1F));
            SetBrush(res, "VolumeIconEmptyBrush", Color.FromRgb(0x6E, 0x6E, 0x73));
            SetBrush(res, "ModeTrackBrush", useAcrylic ? Color.FromArgb(0x88, 0xE4, 0xE6, 0xEE) : Color.FromRgb(0xE8, 0xE8, 0xEE));
            SetBrush(res, "ModeInactiveIconBrush", Color.FromRgb(0x1D, 0x1D, 0x1F));
            SetBrush(res, "ModeActiveIconBrush", Colors.White);
            SetBrush(res, "HeroGlowBrush", Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "ButtonPrimaryBrush", Color.FromRgb(0x00, 0x7A, 0xFF));
            SetBrush(res, "ButtonPrimaryTextBrush", Colors.White);

            res["WindowRimBrush"] = MakeVerticalRim(0xCC, 0x55, 0x33, 0x55, Colors.White);
            res["GlassRimBrush"] = MakeVerticalRim(0xCC, 0x42, 0x24, 0x48, Colors.White);
            res["ModeTrackRimBrush"] = MakeVerticalRim(0xDD, 0x48, 0x28, 0x58, Colors.White);
        }

        res["ActivePillBrush"] = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(isDark ? Color.FromRgb(0x3C, 0xA9, 0xFF) : Color.FromRgb(0x28, 0x99, 0xFF), 0.0),
                new(isDark ? Color.FromRgb(0x0A, 0x84, 0xFF) : Color.FromRgb(0x00, 0x7A, 0xFF), 0.52),
                new(isDark ? Color.FromRgb(0x00, 0x66, 0xE0) : Color.FromRgb(0x00, 0x60, 0xD4), 1.0)
            },
            new Point(0, 0), new Point(0, 1));

        res["ActivePillRimBrush"] = MakeVerticalRim(0x9A, 0x2E, 0x22, 0x44, Colors.White);
    }

    private static void SetBrush(ResourceDictionary res, string key, Color color)
    {
        res[key] = new SolidColorBrush(color);
    }

    private static LinearGradientBrush MakeVerticalRim(byte a0, byte a1, byte a2, byte a3, Color baseColor) =>
        new(
            new GradientStopCollection
            {
                new(Color.FromArgb(a0, baseColor.R, baseColor.G, baseColor.B), 0.0),
                new(Color.FromArgb(a1, baseColor.R, baseColor.G, baseColor.B), 0.35),
                new(Color.FromArgb(a2, baseColor.R, baseColor.G, baseColor.B), 0.72),
                new(Color.FromArgb(a3, baseColor.R, baseColor.G, baseColor.B), 1.0)
            },
            new Point(0, 0), new Point(0, 1));
}

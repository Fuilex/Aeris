using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aeris.App.DesignSystem;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.Core.Models;
using Aeris.Windows.Services;

namespace Aeris.App.Views;

/// <summary>
/// Renders high-resolution, pixel-accurate composite showcase PNGs for README/docs
/// directly from live Aeris windows (D3D11 Liquid Glass GPU OutputRT + crisp WPF UI).
/// Invoked strictly via CLI flag: Aeris.exe --export-docs-images &lt;outputDir&gt;.
/// </summary>
internal static class DocsShowcaseExporter
{
    public static void ExportAll(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        SpringScheduler.ReduceMotionOverride = true;

        ExportHeroShowcase(Path.Combine(outputDir, "hero-showcase.png"));
        ExportEqualizerShowcase(Path.Combine(outputDir, "equalizer-showcase.png"));
        ExportWelcomeShowcase(Path.Combine(outputDir, "welcome-showcase.png"));
        ExportStyleAndPopupShowcase(Path.Combine(outputDir, "settings-popup.png"));
    }

    private static void FlushDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private static void ExportHeroShowcase(string outPath)
    {
        // 1. Left: Default Obsidian Dark + AirPods Pro 2 USB-C (Noise Cancellation)
        BitmapSource shotObsidian = CaptureMainWindowShot(
            AppThemePreference.Dark, ThemeService.StyleObsidian, presetIndex: 0,
            ListeningMode.NoiseCancellation, waveSec: 0.36);

        // 2. Center: Sapphire Dark + AirPods Pro 2 USB-C (Adaptive Audio waves)
        BitmapSource shotSapphire = CaptureMainWindowShot(
            AppThemePreference.Dark, ThemeService.StyleAuroraBlue, presetIndex: 0,
            ListeningMode.Adaptive, waveSec: 0.56);

        // 3. Right: Glass Light + AirPods Max (Transparency)
        BitmapSource shotLight = CaptureMainWindowShot(
            AppThemePreference.Light, ThemeService.StylePureGlass, presetIndex: 3,
            ListeningMode.Transparency, waveSec: 0.38);

        const int canvasW = 1600;
        const int canvasH = 920;
        const double cardW = 436.0;
        const double cardH = 748.0;
        const double gap = 46.0;
        double totalW = cardW * 3 + gap * 2;
        double startX = (canvasW - totalW) * 0.5;
        double ySide = (canvasH - cardH) * 0.5 + 8;
        double yCenter = (canvasH - cardH) * 0.5 - 10;

        RenderStudioCanvas(canvasW, canvasH, outPath, dc =>
        {
            DrawFramedCard(dc, shotObsidian, new Rect(startX, ySide, cardW, cardH), 12);
            DrawFramedCard(dc, shotLight, new Rect(startX + (cardW + gap) * 2, ySide, cardW, cardH), 12);
            DrawFramedCard(dc, shotSapphire, new Rect(startX + cardW + gap, yCenter, cardW, cardH), 12, elevated: true);
        });
    }

    private static void ExportEqualizerShowcase(string outPath)
    {
        // Realistic musical 48-band spectrum curve for showcase capture
        float[] spectrum = new float[48];
        for (int i = 0; i < 48; i++)
        {
            double x = i / 47.0;
            double bass = Math.Exp(-Math.Pow((x - 0.14) / 0.13, 2)) * 0.86;
            double mid = Math.Exp(-Math.Pow((x - 0.48) / 0.17, 2)) * 0.58;
            double high = Math.Exp(-Math.Pow((x - 0.80) / 0.15, 2)) * 0.68;
            double ripple = 0.14 * Math.Sin(i * 1.45) + 0.09 * Math.Cos(i * 2.7);
            spectrum[i] = (float)Math.Clamp(bass + mid + high + ripple, 0.08, 0.95);
        }

        BitmapSource shotRec = CaptureEqualizerShot(isCustom: false, 50, 50, 50, ReadOnlySpan<float>.Empty);
        BitmapSource shotCustom = CaptureEqualizerShot(isCustom: true, 72, 36, 66, spectrum);

        const int canvasW = 1440;
        const int canvasH = 880;
        const double cardW = 436.0;
        const double cardH = 748.0;
        const double gap = 72.0;
        double startX = (canvasW - (cardW * 2 + gap)) * 0.5;
        double topY = (canvasH - cardH) * 0.5;

        RenderStudioCanvas(canvasW, canvasH, outPath, dc =>
        {
            DrawFramedCard(dc, shotRec, new Rect(startX, topY, cardW, cardH), 12);
            DrawFramedCard(dc, shotCustom, new Rect(startX + cardW + gap, topY, cardW, cardH), 12, elevated: true);
        });
    }

    private static void ExportWelcomeShowcase(string outPath)
    {
        BitmapSource step0 = CaptureWelcomeShot(step: 0);
        BitmapSource step1 = CaptureWelcomeShot(step: 1);

        const int canvasW = 1360;
        const int canvasH = 760;
        double aspect = (double)step0.PixelWidth / Math.Max(1, step0.PixelHeight);
        double cardH = 620.0;
        double cardW = cardH * aspect;
        double gap = 48.0;
        double startX = (canvasW - (cardW * 2 + gap)) * 0.5;
        double topY = (canvasH - cardH) * 0.5;

        RenderStudioCanvas(canvasW, canvasH, outPath, dc =>
        {
            DrawFramedCard(dc, step0, new Rect(startX, topY, cardW, cardH), 16);
            DrawFramedCard(dc, step1, new Rect(startX + cardW + gap, topY, cardW, cardH), 16);
        });
    }

    private static void ExportStyleAndPopupShowcase(string outPath)
    {
        BitmapSource shotStyle = CaptureStyleViewShot();
        BitmapSource shotConnectedPopup = CapturePopupShot(otherDevice: false);
        BitmapSource shotOtherDevicePopup = CapturePopupShot(otherDevice: true);

        const int canvasW = 1360;
        const int canvasH = 820;
        const double styleW = 436.0;
        const double styleH = 748.0;
        double popW = 420.0;
        double pop1H = popW * ((double)shotConnectedPopup.PixelHeight / Math.Max(1, shotConnectedPopup.PixelWidth));
        double pop2H = popW * ((double)shotOtherDevicePopup.PixelHeight / Math.Max(1, shotOtherDevicePopup.PixelWidth));

        double totalW = styleW + 72.0 + popW;
        double leftX = (canvasW - totalW) * 0.5;
        double rightX = leftX + styleW + 72.0;
        double popStackH = pop1H + 34.0 + pop2H;
        double popStartY = (canvasH - popStackH) * 0.5;

        RenderStudioCanvas(canvasW, canvasH, outPath, dc =>
        {
            DrawFramedCard(dc, shotStyle, new Rect(leftX, (canvasH - styleH) * 0.5, styleW, styleH), 12);
            DrawFramedCard(dc, shotConnectedPopup, new Rect(rightX, popStartY, popW, pop1H), 18);
            DrawFramedCard(dc, shotOtherDevicePopup, new Rect(rightX, popStartY + pop1H + 34.0, popW, pop2H), 18);
        });
    }

    private static BitmapSource CaptureMainWindowShot(
        AppThemePreference theme,
        string style,
        int presetIndex,
        ListeningMode mode,
        double waveSec)
    {
        using var mgr = new AirPodsManager(isDemoMode: true);
        mgr.Settings.Language = "en";
        mgr.Settings.Theme = theme;
        mgr.Settings.BackgroundStyle = style;
        mgr.Settings.EnableTransparency = false;
        mgr.Settings.AccentColorHex = "#0A84FF";
        mgr.Settings.ReduceMotion = true;
        Loc.Current.Language = "en";
        mgr.SelectDemoPreset(presetIndex);

        var win = new MainWindow(mgr, () => null, () => { })
        {
            ShowInTaskbar = false,
            Left = -2400,
            Top = 80
        };
        win.SetAllowRealClose();
        win.HideDemoChromeForPreview();
        win.Show();
        FlushDispatcher();
        win.ApplyCurrentThemeAndBackdrop();
        FlushDispatcher();
        win.AdvanceModeVisualizerForDocs(mode, waveSec);
        FlushDispatcher();
        BitmapSource shot = win.CaptureCompositeWindowForDocs();
        win.Close();
        FlushDispatcher();
        return shot;
    }

    private static BitmapSource CaptureEqualizerShot(bool isCustom, int low, int mid, int high, ReadOnlySpan<float> spectrum)
    {
        using var mgr = new AirPodsManager(isDemoMode: true);
        mgr.Settings.Language = "en";
        mgr.Settings.Theme = AppThemePreference.Dark;
        mgr.Settings.BackgroundStyle = ThemeService.StyleObsidian;
        mgr.Settings.EnableTransparency = false;
        mgr.Settings.AccentColorHex = "#0A84FF";
        mgr.Settings.ReduceMotion = true;
        Loc.Current.Language = "en";
        mgr.SelectDemoPreset(0);

        var win = new MainWindow(mgr, () => null, () => { })
        {
            ShowInTaskbar = false,
            Left = -2400,
            Top = 80
        };
        win.SetAllowRealClose();
        win.HideDemoChromeForPreview();
        win.Show();
        FlushDispatcher();
        win.ApplyCurrentThemeAndBackdrop();
        win.SnapNavigationForDocs(showSettings: false, showStyle: false, showEqualizer: true);
        FlushDispatcher();
        win.EqualizerPanel.PrepareDocsPreview(isCustom, low, mid, high, spectrum);
        win.UpdateLayout();
        FlushDispatcher();
        BitmapSource shot = win.CaptureCompositeWindowForDocs();
        win.Close();
        FlushDispatcher();
        return shot;
    }

    private static BitmapSource CaptureStyleViewShot()
    {
        using var mgr = new AirPodsManager(isDemoMode: true);
        mgr.Settings.Language = "en";
        mgr.Settings.Theme = AppThemePreference.Dark;
        mgr.Settings.BackgroundStyle = ThemeService.StyleObsidian;
        mgr.Settings.EnableTransparency = false;
        mgr.Settings.AccentColorHex = "#0A84FF";
        mgr.Settings.ReduceMotion = true;
        Loc.Current.Language = "en";
        mgr.SelectDemoPreset(0);

        var win = new MainWindow(mgr, () => null, () => { })
        {
            ShowInTaskbar = false,
            Left = -2400,
            Top = 80
        };
        win.SetAllowRealClose();
        win.HideDemoChromeForPreview();
        win.Show();
        FlushDispatcher();
        win.ApplyCurrentThemeAndBackdrop();
        win.SnapNavigationForDocs(showSettings: false, showStyle: true, showEqualizer: false);
        FlushDispatcher();
        BitmapSource shot = win.CaptureCompositeWindowForDocs();
        win.Close();
        FlushDispatcher();
        return shot;
    }

    private static BitmapSource CaptureWelcomeShot(int step)
    {
        using var mgr = new AirPodsManager(isDemoMode: true);
        mgr.Settings.Language = "en";
        mgr.Settings.Theme = AppThemePreference.Dark;
        mgr.Settings.BackgroundStyle = ThemeService.StyleObsidian;
        mgr.Settings.EnableTransparency = false;
        mgr.Settings.AccentColorHex = "#0A84FF";
        mgr.Settings.ReduceMotion = true;
        Loc.Current.Language = "en";
        ThemeService.Apply(AppThemePreference.Dark, false, 0.85, string.Empty, "#0A84FF", ThemeService.StyleObsidian);

        var win = new WelcomeWindow(mgr, () => { })
        {
            ShowInTaskbar = false,
            Left = -2400,
            Top = 80
        };
        win.Show();
        FlushDispatcher();
        if (step > 0)
        {
            win.JumpToStep(step);
            FlushDispatcher();
        }
        win.UpdateLayout();
        FlushDispatcher();
        BitmapSource shot = CaptureWpfElement(win.Content as FrameworkElement ?? win, scale: 2.0);
        win.Close();
        FlushDispatcher();
        return shot;
    }

    private static BitmapSource CapturePopupShot(bool otherDevice)
    {
        using var mgr = new AirPodsManager(isDemoMode: true);
        mgr.Settings.Language = "en";
        mgr.Settings.Theme = AppThemePreference.Dark;
        mgr.Settings.BackgroundStyle = ThemeService.StyleObsidian;
        mgr.Settings.EnableTransparency = false;
        mgr.Settings.AccentColorHex = "#0A84FF";
        mgr.Settings.ReduceMotion = true;
        Loc.Current.Language = "en";
        ThemeService.Apply(AppThemePreference.Dark, false, 0.85, string.Empty, "#0A84FF", ThemeService.StyleObsidian);

        var popup = new ConnectionPopupWindow
        {
            ShowInTaskbar = false,
            Left = -2400,
            Top = 80
        };
        if (otherDevice)
            popup.ShowConnectedToOtherDevice(mgr.CurrentState, mgr.AssetManager, AppThemePreference.Dark, false, 0.65, "clear");
        else
            popup.ShowForDevice(mgr.CurrentState, mgr.AssetManager, AppThemePreference.Dark, false, 0.65, "clear");

        FlushDispatcher();
        popup.UpdateLayout();
        FlushDispatcher();
        BitmapSource shot = CaptureWpfElement(popup.Content as FrameworkElement ?? popup, scale: 2.0);
        popup.Close();
        FlushDispatcher();
        return shot;
    }

    private static BitmapSource CaptureWpfElement(FrameworkElement element, double scale)
    {
        double w = element.ActualWidth > 10 ? element.ActualWidth : element.Width;
        double h = element.ActualHeight > 10 ? element.ActualHeight : element.Height;
        int pxW = Math.Max(64, (int)Math.Round(w * scale));
        int pxH = Math.Max(64, (int)Math.Round(h * scale));
        double dpi = 96.0 * scale;

        var rtb = new RenderTargetBitmap(pxW, pxH, dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(element);
        rtb.Freeze();
        return rtb;
    }

    private static void RenderStudioCanvas(int width, int height, string outPath, Action<DrawingContext> drawContent)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromRgb(0x09, 0x0C, 0x13), 0.0),
                    new(Color.FromRgb(0x0D, 0x13, 0x20), 0.52),
                    new(Color.FromRgb(0x08, 0x0A, 0x10), 1.0)
                },
                new Point(0, 0), new Point(1, 1));
            dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, width, height), 20, 20);

            var glow = new RadialGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(0x28, 0x28, 0x68, 0xD8), 0.0),
                    new(Color.FromArgb(0x0C, 0x38, 0xBD, 0xF8), 0.50),
                    new(Color.FromArgb(0x00, 0x0A, 0x0E, 0x18), 1.0)
                })
            {
                Center = new Point(0.50, 0.22),
                GradientOrigin = new Point(0.50, 0.22),
                RadiusX = 0.58,
                RadiusY = 0.52
            };
            dc.DrawRoundedRectangle(glow, null, new Rect(0, 0, width, height), 20, 20);

            drawContent(dc);

            dc.DrawRoundedRectangle(
                null,
                new Pen(new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)), 1.0),
                new Rect(0.5, 0.5, width - 1, height - 1),
                20, 20);
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outPath);
        enc.Save(fs);
    }

    private static void DrawFramedCard(DrawingContext dc, BitmapSource bmp, Rect rect, double radius, bool elevated = false)
    {
        for (int i = 5; i >= 1; i--)
        {
            double expand = i * (elevated ? 5.5 : 4.2);
            double dy = i * (elevated ? 4.2 : 3.2);
            byte alpha = (byte)(elevated ? (26 - i * 4) : (20 - i * 3));
            var shadowRect = new Rect(rect.X - expand, rect.Y + dy - expand * 0.35, rect.Width + expand * 2, rect.Height + expand * 1.4);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0)), null, shadowRect, radius + expand * 0.4, radius + expand * 0.4);
        }

        var clip = new RectangleGeometry(rect, radius, radius);
        dc.PushClip(clip);
        dc.DrawImage(bmp, rect);
        dc.Pop();

        dc.DrawRoundedRectangle(
            null,
            new Pen(new SolidColorBrush(Color.FromArgb(elevated ? (byte)0x42 : (byte)0x28, 0xFF, 0xFF, 0xFF)), 1.0),
            rect,
            radius, radius);
    }
}

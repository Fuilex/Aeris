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

    /// <summary>
    /// Renders a deterministic 30 FPS animated product tour (all signature Aeris animations:
    /// Listening Modes + GPU waves, Spring Volume Slider, Hardware iOS 27 Equalizer + Liquid Glass
    /// grab lens + live spectrum, Settings/Style slide & live themes) as numbered PNG frames.
    /// </summary>
    public static void ExportVideoFrames(string framesDir)
    {
        Directory.CreateDirectory(framesDir);
        SpringScheduler.ReduceMotionOverride = false;

        using var mgr = new AirPodsManager(isDemoMode: true);
        mgr.Settings.Language = "en";
        mgr.Settings.Theme = AppThemePreference.Dark;
        mgr.Settings.BackgroundStyle = ThemeService.StyleObsidian;
        mgr.Settings.EnableTransparency = false;
        mgr.Settings.AccentColorHex = "#0A84FF";
        mgr.Settings.ReduceMotion = false;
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
        win.SetModeAnimatedForDocs(ListeningMode.Off);
        win.SetVolumeAnimatedForDocs(0.45f);
        for (int i = 0; i < 12; i++) win.StepAnimationForDocs(1.0 / 30.0);

        const int fps = 30;
        const double dt = 1.0 / fps;
        const int totalFrames = 300; // 10.0 seconds seamless tour
        const int outW = 640;
        const int outH = 820;

        var captionTypeface = new Typeface(
            new FontFamily("SF Pro Display, Inter, Segoe UI Variable Display, Segoe UI"),
            FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        for (int f = 0; f < totalFrames; f++)
        {
            double t = f * dt;
            string caption;

            // Scene 1 (0.0 - 3.8s): Listening Modes + GPU Acoustic Waves + Elastic Capsule
            if (f == 8) win.SetModeAnimatedForDocs(ListeningMode.Transparency);
            else if (f == 42) win.SetModeAnimatedForDocs(ListeningMode.Adaptive);
            else if (f == 80) win.SetModeAnimatedForDocs(ListeningMode.NoiseCancellation);

            // Scene 2 (3.8 - 5.6s): Spring Volume Slider + 3-Wave SF Icon
            if (f == 114) win.SetVolumeAnimatedForDocs(1.00f);
            else if (f == 134) win.SetVolumeAnimatedForDocs(0.18f);
            else if (f == 152) win.SetVolumeAnimatedForDocs(0.74f);

            // Scene 3 (5.6 - 8.4s): Hardware iOS 27 Equalizer + Live Spectrum + Liquid Glass Grab Lens
            if (f == 168)
            {
                win.EqualizerPanel.PrepareDocsPreview(true, 50, 50, 50, ReadOnlySpan<float>.Empty);
                win.NavigateAnimatedForDocs("equalizer");
            }
            if (f is >= 174 and < 252)
            {
                double eqT = (f - 174) * dt;
                int low = (int)Math.Round(50 + 26 * Math.Sin(eqT * 2.1));
                int mid = (int)Math.Round(50 - 16 * Math.Sin(eqT * 1.6));
                int high = (int)Math.Round(50 + 24 * Math.Cos(eqT * 1.9 - 0.7));
                int grab = eqT < 1.25 ? 0 : 2;
                win.EqualizerPanel.StepDocsEqualizerFrame(eqT, low, mid, high, grab);
            }

            // Scene 4 (8.4 - 10.0s): Return & Live Style / Theme Switching
            if (f == 252) win.NavigateAnimatedForDocs("main");
            if (f == 266)
            {
                mgr.Settings.BackgroundStyle = ThemeService.StyleAuroraBlue;
                win.ApplyCurrentThemeAndBackdrop();
                win.SetModeAnimatedForDocs(ListeningMode.Adaptive);
            }
            if (f == 284)
            {
                mgr.Settings.BackgroundStyle = ThemeService.StyleObsidian;
                win.ApplyCurrentThemeAndBackdrop();
                win.SetModeAnimatedForDocs(ListeningMode.Off);
            }

            if (f < 114) caption = "Listening Modes & GPU Acoustic Waves";
            else if (f < 168) caption = "Spring Volume Control (60–240 Hz)";
            else if (f < 252) caption = "Hardware iOS 27 Equalizer & Liquid Glass";
            else caption = "Obsidian, Sapphire & Liquid Glass Themes";

            win.StepAnimationForDocs(dt);
            BitmapSource shot = win.CaptureCompositeWindowForDocs(stepGpu: false);

            string framePath = Path.Combine(framesDir, $"frame_{f:D4}.png");
            RenderStudioCanvas(outW, outH, framePath, dc =>
            {
                const double cardW = 416.0;
                const double cardH = 714.0;
                double cardX = (outW - cardW) * 0.5;
                double cardY = 28.0;
                DrawFramedCard(dc, shot, new Rect(cardX, cardY, cardW, cardH), 12, elevated: true);

                // Minimalist chapter caption pill below the window
                var ft = new FormattedText(
                    caption,
                    System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    captionTypeface,
                    13.5,
                    new SolidColorBrush(Color.FromRgb(0xE8, 0xEA, 0xF0)),
                    1.0);
                double pillW = ft.Width + 28.0;
                double pillH = 28.0;
                double pillX = (outW - pillW) * 0.5;
                double pillY = cardY + cardH + 24.0;
                dc.DrawRoundedRectangle(
                    new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
                    new Pen(new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)), 0.8),
                    new Rect(pillX, pillY, pillW, pillH), 14, 14);
                dc.DrawText(ft, new Point(pillX + 14.0, pillY + (pillH - ft.Height) * 0.5));
            });
        }

        win.Close();
        FlushDispatcher();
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

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aeris.App.DesignSystem;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.Core.Models;
using Aeris.Core.Services;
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
        ExportSettingsV3Showcase(Path.Combine(outputDir, "settings-v3-showcase.png"));
        ExportWelcomeShowcase(Path.Combine(outputDir, "welcome-showcase.png"));
        ExportStyleAndPopupShowcase(Path.Combine(outputDir, "settings-popup.png"));
    }

    /// <summary>
    /// Renders a deterministic 30 FPS animated product tour covering:
    /// Welcome Menu, Listening Modes + GPU waves, smoothly dragged Spring Volume Slider,
    /// Hardware iOS 27 Equalizer + Liquid Glass grab lens, live themes, and Tray Menu.
    /// </summary>
    public static void ExportVideoFrames(string framesDir)
    {
        Directory.CreateDirectory(framesDir);
        SpringScheduler.ReduceMotionOverride = false;
        SpringScheduler.ForceMotionForDocs = true;
        try
        {
        using var mgr = new AirPodsManager(isDemoMode: true);
        mgr.Settings.Language = "en";
        mgr.Settings.Theme = AppThemePreference.Dark;
        mgr.Settings.BackgroundStyle = ThemeService.StyleObsidian;
        mgr.Settings.EnableTransparency = false;
        mgr.Settings.AccentColorHex = "#0A84FF";
        mgr.Settings.ReduceMotion = false;
        mgr.Settings.AllowOffModeInBar = true;
        Loc.Current.Language = "en";
        mgr.SelectDemoPreset(0);
        ThemeService.Apply(AppThemePreference.Dark, false, 0.85, string.Empty, "#0A84FF", ThemeService.StyleObsidian);

        const int fps = 30;
        const double dt = 1.0 / fps;
        const int outW = 640;
        const int outH = 820;
        int frameIndex = 0;

        var captionTypeface = new Typeface(
            new FontFamily("SF Pro Display, Inter, Segoe UI Variable Display, Segoe UI"),
            FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        void DrawCaptionPill(DrawingContext dc, string caption, double pillY)
        {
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
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
                new Pen(new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)), 0.8),
                new Rect(pillX, pillY, pillW, pillH), 14, 14);
            dc.DrawText(ft, new Point(pillX + 14.0, pillY + (pillH - ft.Height) * 0.5));
        }

        // --- Part A: Welcome Menu Animation with REAL Case Open & Reveal (3.6s = 108 frames) ---
        {
            var welcome = new WelcomeWindow(mgr, () => { })
            {
                ShowInTaskbar = false,
                Left = -2400,
                Top = 80
            };
            welcome.Show();
            FlushDispatcher();
            welcome.PrepareForDocsExport(keepSequenceIfAvailable: true);
            var seq = welcome.TryResolveDocsSequenceSet();
            FlushDispatcher();

            for (int f = 0; f < 108; f++)
            {
                if (seq is not null)
                {
                    if (f < 42)
                    {
                        double u = f / 41.0;
                        double eased = 1.0 - Math.Pow(1.0 - u, 2.2);
                        int openIdx = Math.Clamp((int)Math.Round(eased * (seq.OpenFrameCount - 1)), 0, seq.OpenFrameCount - 1);
                        welcome.ShowDocsSequenceFrame(seq.OpenDirectory, openIdx, 0.70);
                    }
                    else if (f < 72 && seq.HasReveal)
                    {
                        double u = (f - 42) / 29.0;
                        int revIdx = Math.Clamp((int)Math.Round(u * (seq.RevealFrameCount - 1)), 0, seq.RevealFrameCount - 1);
                        welcome.ShowDocsSequenceFrame(seq.RevealDirectory!, revIdx, Math.Max(0.0, 0.70 * (1.0 - u)));
                    }
                }

                if (f == 42) welcome.SetSlideForDocs(1);
                if (f == 52) welcome.SelectModeForDocs(1);
                if (f == 60 && welcome.ActiveSlide1ModeCount > 2) welcome.SelectModeForDocs(2);
                if (f == 68 && welcome.ActiveSlide1ModeCount > 3) welcome.SelectModeForDocs(3);
                if (f == 80) welcome.SetSlideForDocs(2);

                SpringScheduler.StepManualForDocs(dt * 0.5);
                SpringScheduler.StepManualForDocs(dt * 0.5);
                welcome.UpdateLayout();

                BitmapSource shot = CaptureWpfElement(welcome.Content as FrameworkElement ?? welcome, scale: 2.0);
                double wDip = (welcome.Content as FrameworkElement)?.ActualWidth ?? welcome.Width;
                double hDip = (welcome.Content as FrameworkElement)?.ActualHeight ?? welcome.Height;

                string framePath = Path.Combine(framesDir, $"frame_{frameIndex++:D4}.png");
                RenderStudioCanvas(outW, outH, framePath, dc =>
                {
                    double cardW = 486.0;
                    double cardH = cardW * (hDip / Math.Max(1.0, wDip));
                    if (cardH > 690.0) { cardH = 690.0; cardW = cardH * (wDip / Math.Max(1.0, hDip)); }
                    double cardX = (outW - cardW) * 0.5;
                    double cardY = (742.0 - cardH) * 0.5 + 14.0;
                    DrawFramedCard(dc, shot, new Rect(cardX, cardY, cardW, cardH), 14, elevated: true);
                    DrawCaptionPill(dc, "Welcome Tour & First-Run Setup", 766.0);
                });
            }

            welcome.Close();
            FlushDispatcher();
        }

        // --- Part B: Main Window Tour (8.4s = 252 frames) ---
        {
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
            // Prime D3D11 glass renderer & ModeBar layout before frame 0
            _ = win.CaptureCompositeWindowForDocs(stepGpu: true);
            win.SetModeAnimatedForDocs(ListeningMode.Off);
            win.SetVolumeAnimatedForDocs(0.45f);
            for (int i = 0; i < 18; i++) win.StepAnimationForDocs(dt);

            const int mainFrames = 252;
            for (int f = 0; f < mainFrames; f++)
            {
                string caption;

                // Scene 1 (0.0 - 3.0s): Listening Modes + GPU Acoustic Waves + Elastic Capsule
                if (f == 6) win.SetModeAnimatedForDocs(ListeningMode.Transparency);
                else if (f == 34) win.SetModeAnimatedForDocs(ListeningMode.Adaptive);
                else if (f == 62) win.SetModeAnimatedForDocs(ListeningMode.NoiseCancellation);

                // Scene 2 (3.0 - 5.2s): Smoothly Dragged Volume Slider (continuous frame-by-frame curve)
                if (f is >= 90 and < 156)
                {
                    double u = (f - 90) / 65.0;
                    float vol;
                    if (u < 0.36)
                    {
                        double k = u / 0.36;
                        k = k * k * (3.0 - 2.0 * k);
                        vol = (float)(0.45 + 0.55 * k); // 0.45 -> 1.00
                    }
                    else if (u < 0.72)
                    {
                        double k = (u - 0.36) / 0.36;
                        k = k * k * (3.0 - 2.0 * k);
                        vol = (float)(1.00 - 0.88 * k); // 1.00 -> 0.12
                    }
                    else
                    {
                        double k = (u - 0.72) / 0.28;
                        k = k * k * (3.0 - 2.0 * k);
                        vol = (float)(0.12 + 0.66 * k); // 0.12 -> 0.78
                    }
                    win.SetVolumeAnimatedForDocs(vol);
                }

                // Scene 3 (5.2 - 7.3s): Hardware iOS 27 Equalizer + Live Spectrum + Liquid Glass Grab Lens
                if (f == 156)
                {
                    win.EqualizerPanel.PrepareDocsPreview(true, 50, 50, 50, ReadOnlySpan<float>.Empty);
                    win.NavigateAnimatedForDocs("equalizer");
                }
                if (f is >= 162 and < 218)
                {
                    double eqT = (f - 162) * dt;
                    int low = (int)Math.Round(50 + 26 * Math.Sin(eqT * 2.2));
                    int mid = (int)Math.Round(50 - 16 * Math.Sin(eqT * 1.7));
                    int high = (int)Math.Round(50 + 24 * Math.Cos(eqT * 2.0 - 0.7));
                    int grab = eqT < 1.0 ? 0 : 2;
                    win.EqualizerPanel.StepDocsEqualizerFrame(eqT, low, mid, high, grab);
                }

                // Scene 4 (7.3 - 8.4s): Return & Live Style / Theme Switching
                if (f == 218) win.NavigateAnimatedForDocs("main");
                if (f == 228)
                {
                    mgr.Settings.BackgroundStyle = ThemeService.StyleAuroraBlue;
                    win.ApplyCurrentThemeAndBackdrop();
                    win.SetModeAnimatedForDocs(ListeningMode.Adaptive);
                }
                if (f == 240)
                {
                    mgr.Settings.BackgroundStyle = ThemeService.StyleObsidian;
                    win.ApplyCurrentThemeAndBackdrop();
                    win.SetModeAnimatedForDocs(ListeningMode.Off);
                }

                if (f < 90) caption = "Listening Modes & GPU Acoustic Waves";
                else if (f < 156) caption = "Smooth Spring Volume Slider (60–240 Hz)";
                else if (f < 218) caption = "Hardware iOS 27 Equalizer & Liquid Glass";
                else caption = "Obsidian, Sapphire & Liquid Glass Themes";

                win.StepAnimationForDocs(dt);
                BitmapSource shot = win.CaptureCompositeWindowForDocs(stepGpu: false);

                string framePath = Path.Combine(framesDir, $"frame_{frameIndex++:D4}.png");
                RenderStudioCanvas(outW, outH, framePath, dc =>
                {
                    const double cardW = 416.0;
                    const double cardH = 714.0;
                    double cardX = (outW - cardW) * 0.5;
                    double cardY = 28.0;
                    DrawFramedCard(dc, shot, new Rect(cardX, cardY, cardW, cardH), 12, elevated: true);
                    DrawCaptionPill(dc, caption, cardY + cardH + 24.0);
                });
            }

            win.Close();
            FlushDispatcher();
        }

        // --- Part C: System Tray Menu Animation (1.8s = 54 frames) ---
        {
            var tray = new TrayMenuWindow
            {
                ShowInTaskbar = false,
                Left = -2400,
                Top = 80
            };
            ListeningMode[] trayModes = [ListeningMode.NoiseCancellation, ListeningMode.Transparency, ListeningMode.Adaptive];

            BitmapSource BuildTrayShot(ListeningMode activeMode)
            {
                var model = new TrayMenuModel(
                    "AirPods Pro 2 (USB-C)",
                    "L 92% · R 88% · Case 74%",
                    true,
                    [ListeningMode.Off, ListeningMode.Transparency, ListeningMode.Adaptive, ListeningMode.NoiseCancellation],
                    activeMode,
                    true,
                    "en");
                tray.ShowAtCursor(model, AppThemePreference.Dark, false, "clear", 0.65);
                tray.Left = -2400;
                tray.Top = 80;
                tray.UpdateLayout();
                FlushDispatcher();
                return CaptureWpfElement(tray.Content as FrameworkElement ?? tray, scale: 2.0);
            }

            BitmapSource shotAnc = BuildTrayShot(trayModes[0]);
            BitmapSource shotTrans = BuildTrayShot(trayModes[1]);
            BitmapSource shotAdapt = BuildTrayShot(trayModes[2]);
            double trayW = (tray.Content as FrameworkElement)?.ActualWidth ?? 268.0;
            double trayH = (tray.Content as FrameworkElement)?.ActualHeight ?? 360.0;
            tray.Close();
            FlushDispatcher();

            for (int f = 0; f < 54; f++)
            {
                // Spring open from bottom-right like Windows taskbar tray
                double popT = Math.Min(1.0, f / 12.0);
                double ease = 1.0 - Math.Pow(1.0 - popT, 3.0);
                double scale = 0.90 + 0.10 * ease;
                double offsetY = (1.0 - ease) * 26.0;
                double opacity = Math.Clamp(popT * 1.35, 0.0, 1.0);

                BitmapSource activeShot = f < 24 ? shotAnc : f < 39 ? shotTrans : shotAdapt;
                string framePath = Path.Combine(framesDir, $"frame_{frameIndex++:D4}.png");
                RenderStudioCanvas(outW, outH, framePath, dc =>
                {
                    double cardW = Math.Min(360.0, trayW * 1.24);
                    double cardH = cardW * (trayH / Math.Max(1.0, trayW));
                    double cardX = (outW - cardW) * 0.5;
                    double cardY = (742.0 - cardH) * 0.5 + 14.0 + offsetY;

                    dc.PushOpacity(opacity);
                    dc.PushTransform(new ScaleTransform(scale, scale, outW * 0.5, cardY + cardH));
                    DrawFramedCard(dc, activeShot, new Rect(cardX, cardY, cardW, cardH), 14, elevated: true);
                    dc.Pop();
                    dc.Pop();

                    DrawCaptionPill(dc, "Unified Liquid Glass System Tray Menu", 766.0);
                });
            }
        }
        // --- Part D: Connection Notification Popup Animation (2.0s = 60 frames) ---
        {
            var popupConnected = new ConnectionPopupWindow
            {
                ShowInTaskbar = false,
                Left = -2400,
                Top = 80
            };
            popupConnected.ShowForDevice(mgr.CurrentState, mgr.AssetManager, AppThemePreference.Dark, false, 0.65, "clear");
            popupConnected.Left = -2400;
            popupConnected.Top = 80;
            FlushDispatcher();

            var popupOther = new ConnectionPopupWindow
            {
                ShowInTaskbar = false,
                Left = -2400,
                Top = 80
            };
            popupOther.ShowConnectedToOtherDevice(mgr.CurrentState, mgr.AssetManager, AppThemePreference.Dark, false, 0.65, "clear");
            popupOther.Left = -2400;
            popupOther.Top = 80;
            FlushDispatcher();
            BitmapSource otherShot = CaptureWpfElement(popupOther.Content as FrameworkElement ?? popupOther, scale: 2.0);
            double otherW = (popupOther.Content as FrameworkElement)?.ActualWidth ?? 418.0;
            double otherH = (popupOther.Content as FrameworkElement)?.ActualHeight ?? 176.0;
            popupOther.Close();
            FlushDispatcher();

            // Resolve local Open sequence for the live case-open inside the connected popup
            string? openDir = null;
            int openCount = 0;
            {
                string? dir = AppContext.BaseDirectory;
                for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(dir); depth++)
                {
                    string cand = Path.Combine(dir, "local-assets", "CaseAnimation", "Frames", "Open");
                    if (Directory.Exists(cand))
                    {
                        openCount = Directory.GetFiles(cand, "*.png").Length;
                        if (openCount > 0) { openDir = cand; break; }
                    }
                    dir = Directory.GetParent(dir)?.FullName;
                }
            }

            double connW = (popupConnected.Content as FrameworkElement)?.ActualWidth ?? 402.0;
            double connH = (popupConnected.Content as FrameworkElement)?.ActualHeight ?? 150.0;

            for (int f = 0; f < 60; f++)
            {
                if (openDir is not null)
                {
                    double u = f / 59.0;
                    double eased = 1.0 - Math.Pow(1.0 - u, 2.0);
                    int idx = Math.Clamp((int)Math.Round(eased * (openCount - 1)), 0, openCount - 1);
                    popupConnected.ShowDocsOpenFrame(openDir, idx);
                }

                popupConnected.UpdateLayout();
                BitmapSource connShot = CaptureWpfElement(popupConnected.Content as FrameworkElement ?? popupConnected, scale: 2.0);

                // Smooth right-edge spring slide-in for Connected popup (f=0..16), then Other-Device popup below (f=22..38)
                double t1 = Math.Clamp(f / 16.0, 0.0, 1.0);
                double e1 = 1.0 - Math.Pow(1.0 - t1, 3.0);
                double slideX1 = (1.0 - e1) * 140.0;
                double op1 = Math.Clamp(t1 * 1.4, 0.0, 1.0);

                double t2 = Math.Clamp((f - 22) / 16.0, 0.0, 1.0);
                double e2 = 1.0 - Math.Pow(1.0 - t2, 3.0);
                double slideX2 = (1.0 - e2) * 140.0;
                double op2 = Math.Clamp(t2 * 1.4, 0.0, 1.0);

                string framePath = Path.Combine(framesDir, $"frame_{frameIndex++:D4}.png");
                RenderStudioCanvas(outW, outH, framePath, dc =>
                {
                    double cardW1 = 468.0;
                    double cardH1 = cardW1 * (connH / Math.Max(1.0, connW));
                    double cardX1 = (outW - cardW1) * 0.5 + slideX1;
                    double cardY1 = 186.0;

                    dc.PushOpacity(op1);
                    DrawFramedCard(dc, connShot, new Rect(cardX1, cardY1, cardW1, cardH1), 16, elevated: true);
                    dc.Pop();

                    if (op2 > 0.01)
                    {
                        double cardW2 = 468.0;
                        double cardH2 = cardW2 * (otherH / Math.Max(1.0, otherW));
                        double cardX2 = (outW - cardW2) * 0.5 + slideX2;
                        double cardY2 = cardY1 + cardH1 + 28.0;

                        dc.PushOpacity(op2);
                        DrawFramedCard(dc, otherShot, new Rect(cardX2, cardY2, cardW2, cardH2), 16, elevated: true);
                        dc.Pop();
                    }

                    DrawCaptionPill(dc, "Live Connection & Device Switch Popups", 766.0);
                });
            }

            popupConnected.Close();
            FlushDispatcher();
        }
        }
        finally
        {
            SpringScheduler.ForceMotionForDocs = false;
        }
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

        // 2. Center: macOS Tahoe Window Style + Sapphire Dark + Adaptive White accent + Adaptive Audio waves
        BitmapSource shotSapphire = CaptureMainWindowShot(
            AppThemePreference.Dark, ThemeService.StyleAuroraBlue, presetIndex: 0,
            ListeningMode.Adaptive, waveSec: 0.56,
            macOsStyle: true, accentHex: ThemeService.AccentWhiteHex);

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
            DrawFramedCard(dc, shotSapphire, new Rect(startX + cardW + gap, yCenter, cardW, cardH), 22, elevated: true);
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

    private static void ExportSettingsV3Showcase(string outPath)
    {
        BitmapSource shotControls = CaptureSettingsViewShot(expandScenarios: false, expandAudio: false, scrollOffset: 340);
        BitmapSource shotAudio = CaptureSettingsViewShot(expandScenarios: false, expandAudio: true, scrollOffset: 1080);
        BitmapSource shotPalette = CaptureStyleViewShot(openPalette: true);

        const int canvasW = 1600;
        const int canvasH = 900;
        const double cardW = 436.0;
        const double cardH = 748.0;
        const double gap = 46.0;
        double totalW = cardW * 3 + gap * 2;
        double startX = (canvasW - totalW) * 0.5;
        double ySide = (canvasH - cardH) * 0.5 + 8;
        double yCenter = (canvasH - cardH) * 0.5 - 10;

        RenderStudioCanvas(canvasW, canvasH, outPath, dc =>
        {
            DrawFramedCard(dc, shotControls, new Rect(startX, ySide, cardW, cardH), 12);
            DrawFramedCard(dc, shotPalette, new Rect(startX + (cardW + gap) * 2, ySide, cardW, cardH), 12);
            DrawFramedCard(dc, shotAudio, new Rect(startX + cardW + gap, yCenter, cardW, cardH), 12, elevated: true);
        });
    }

    private static BitmapSource CaptureSettingsViewShot(bool expandScenarios, bool expandAudio, double scrollOffset)
    {
        using var mgr = new AirPodsManager(isDemoMode: true);
        mgr.Settings.Language = "en";
        mgr.Settings.Theme = AppThemePreference.Dark;
        mgr.Settings.BackgroundStyle = ThemeService.StyleObsidian;
        mgr.Settings.EnableTransparency = false;
        mgr.Settings.AccentColorHex = ThemeService.AccentBlueHex;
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
        win.SnapNavigationForDocs(showSettings: true, showStyle: false, showEqualizer: false);
        FlushDispatcher();
        win.SettingsPanel.PrepareDocsView(expandScenarios, expandAudio, scrollOffset);
        FlushDispatcher();
        BitmapSource shot = win.CaptureCompositeWindowForDocs();
        win.Close();
        FlushDispatcher();
        return shot;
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
        double waveSec,
        bool macOsStyle = false,
        string accentHex = "#0A84FF")
    {
        using var mgr = new AirPodsManager(isDemoMode: true);
        mgr.Settings.Language = "en";
        mgr.Settings.Theme = theme;
        mgr.Settings.BackgroundStyle = style;
        mgr.Settings.EnableTransparency = false;
        mgr.Settings.AccentColorHex = accentHex;
        mgr.Settings.MacOsWindowStyle = macOsStyle;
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

    private static BitmapSource CaptureStyleViewShot(bool openPalette = false)
    {
        using var mgr = new AirPodsManager(isDemoMode: true);
        mgr.Settings.Language = "en";
        mgr.Settings.Theme = AppThemePreference.Dark;
        mgr.Settings.BackgroundStyle = ThemeService.StyleObsidian;
        mgr.Settings.EnableTransparency = false;
        mgr.Settings.AccentColorHex = openPalette ? ThemeService.AccentWhiteHex : ThemeService.AccentBlueHex;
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
        if (openPalette)
        {
            win.StylePanel.PrepareDocsPaletteOpen();
            FlushDispatcher();
        }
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
        win.PrepareForDocsExport(keepSequenceIfAvailable: true);
        var seq = win.TryResolveDocsSequenceSet();
        if (seq is not null)
        {
            if (step == 0)
            {
                win.ShowDocsSequenceFrame(seq.OpenDirectory, Math.Min(CaseAnimationResolver.DefaultOpenStaticFrame, seq.OpenFrameCount - 1), 0.70);
            }
            else if (step == 1 && seq.HasReveal)
            {
                win.ShowDocsSequenceFrame(seq.RevealDirectory!, seq.RevealFrameCount - 1, 0.0);
            }
        }
        if (step > 0)
        {
            win.SetSlideForDocs(step);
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

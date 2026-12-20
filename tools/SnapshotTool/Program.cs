using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aeris.App;
using Aeris.App.DesignSystem;
using Aeris.App.Localization;
using Aeris.App.Motion;
using Aeris.App.Views;
using Aeris.Core.Models;
using Aeris.Windows.Services;

namespace Aeris.SnapshotTool;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        string outDir = args.Length > 0
            ? args[0]
            : Path.Combine(Path.GetTempPath(), "AerisSnapshots");
        Directory.CreateDirectory(outDir);

        string lang = args.Length > 1 ? args[1] : "en";

        var app = new System.Windows.Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Aeris;component/DesignSystem/Tokens.xaml", UriKind.Relative) });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Aeris;component/DesignSystem/ModeIcons.xaml", UriKind.Relative) });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Aeris;component/DesignSystem/LiquidGlassStyles.xaml", UriKind.Relative) });

        SpringScheduler.ReduceMotionOverride = true;

        var manager = new AirPodsManager(isDemoMode: true);
        manager.Settings.Language = lang;
        manager.Settings.Theme = AppThemePreference.Dark;
        manager.Settings.EnableTransparency = true;
        manager.Settings.BlurIntensity = 0.85;
        manager.Settings.ReduceMotion = true;
        manager.Settings.AnimatedBackground = false;
        manager.Settings.BackgroundStyle = ThemeService.StyleAuroraBlue;
        Loc.Current.Language = lang;
        ThemeService.Apply(AppThemePreference.Dark, true, 0.85, null, null, ThemeService.StyleAuroraBlue);

        void CaptureWindow(Window targetWindow, FrameworkElement root, string fileName, bool isDark)
        {
            PumpFrames(targetWindow, 8);
            int w = (int)Math.Ceiling(root.ActualWidth);
            int h = (int)Math.Ceiling(root.ActualHeight);
            if (w <= 0 || h <= 0) return;

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                // Soft blurred wallpaper backdrop behind translucent Acrylic window
                var bg = isDark
                    ? new LinearGradientBrush(Color.FromRgb(0x1E, 0x29, 0x42), Color.FromRgb(0x0D, 0x10, 0x18), 45)
                    : new LinearGradientBrush(Color.FromRgb(0xD8, 0xE4, 0xF5), Color.FromRgb(0xEE, 0xEB, 0xE4), 45);
                dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));

                var blob1 = new RadialGradientBrush(Color.FromArgb(isDark ? (byte)0x5C : (byte)0x68, 0x3A, 0x7E, 0xE8), Colors.Transparent);
                dc.DrawEllipse(blob1, null, new Point(w * 0.28, h * 0.24), w * 0.50, h * 0.34);
                var blob2 = new RadialGradientBrush(Color.FromArgb(isDark ? (byte)0x3E : (byte)0x48, 0x38, 0xB6, 0xA0), Colors.Transparent);
                dc.DrawEllipse(blob2, null, new Point(w * 0.78, h * 0.74), w * 0.45, h * 0.30);

                var vb = new VisualBrush(root)
                {
                    Stretch = Stretch.None,
                    Viewbox = new Rect(0, 0, w, h),
                    ViewboxUnits = BrushMappingMode.Absolute
                };
                dc.DrawRectangle(vb, null, new Rect(0, 0, w, h));
            }

            var rtb = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(Path.Combine(outDir, fileName));
            enc.Save(fs);
            Console.WriteLine($"Saved {fileName} ({w * 2}x{h * 2})");
        }

        // --- MAIN WINDOW SHOTS ---
        var win = new MainWindow(manager, () => null, () => { });
        win.HideDemoChromeForPreview();
        win.Width = 436;
        win.Height = 748;
        win.ShowActivated = false;
        win.WindowStartupLocation = WindowStartupLocation.Manual;
        win.Left = -3200;
        win.Top = -3200;
        win.Show();
        PumpFrames(win, 6);

        // 1. Dark Mode - AirPods Pro 2 USB-C
        manager.SelectDemoPreset(0);
        manager.Settings.Theme = AppThemePreference.Dark;
        win.ApplyCurrentThemeAndBackdrop();
        CaptureWindow(win, (FrameworkElement)win.Content, "main_dark.png", true);

        // 2. Light Mode - AirPods Pro 2 USB-C
        manager.Settings.Theme = AppThemePreference.Light;
        win.ApplyCurrentThemeAndBackdrop();
        CaptureWindow(win, (FrameworkElement)win.Content, "main_light.png", false);

        // 3. Dark Mode - AirPods Max Midnight
        manager.Settings.Theme = AppThemePreference.Dark;
        manager.SelectDemoPreset(3);
        win.ApplyCurrentThemeAndBackdrop();
        CaptureWindow(win, (FrameworkElement)win.Content, "main_max_dark.png", true);

        // 4. Settings View (Dark)
        manager.SelectDemoPreset(0);
        win.ApplyCurrentThemeAndBackdrop();
        win.NavigateToSettings(true);
        CaptureWindow(win, (FrameworkElement)win.Content, "settings_dark.png", true);
        win.NavigateToSettings(false);

        // 5. Hardware Custom Equalizer Views (Neutral 50/50/50 & Custom Curve 78/48/66)
        manager.SetCustomEqAsync(new CustomEqSettings(CustomEqMode.Custom, 50, 50, 50)).GetAwaiter().GetResult();
        win.NavigateToEqualizer(true);
        CaptureWindow(win, (FrameworkElement)win.Content, "equalizer_neutral_dark.png", true);

        manager.SetCustomEqAsync(new CustomEqSettings(CustomEqMode.Custom, 78, 48, 66)).GetAwaiter().GetResult();
        CaptureWindow(win, (FrameworkElement)win.Content, "equalizer_custom_dark.png", true);
        win.NavigateToEqualizer(false);

        // --- CONNECTION POPUP SHOT ---
        var popup = new ConnectionPopupWindow();
        popup.ShowActivated = false;
        popup.Left = -3200;
        popup.Top = -3200;
        popup.ShowForDevice(manager.CurrentState, manager.AssetManager, AppThemePreference.Dark, true, 0.85);
        CaptureWindow(popup, (FrameworkElement)popup.Content, "popup_dark.png", true);
        popup.Close();

        // --- WELCOME WINDOW SHOTS ---
        manager.Settings.Theme = AppThemePreference.Dark;
        ThemeService.Apply(AppThemePreference.Dark, true, 0.85);
        var welcome = new WelcomeWindow(manager, () => { });
        welcome.ShowActivated = false;
        welcome.WindowStartupLocation = WindowStartupLocation.Manual;
        welcome.Left = -3200;
        welcome.Top = -3200;
        welcome.Show();
        PumpFrames(welcome, 6);
        CaptureWindow(welcome, (FrameworkElement)welcome.Content, "welcome_0_dark.png", true);

        welcome.JumpToStep(1);
        CaptureWindow(welcome, (FrameworkElement)welcome.Content, "welcome_1_dark.png", true);
        welcome.Close();

        win.SetAllowRealClose();
        win.Close();
        manager.Dispose();
        return 0;
    }

    private static void PumpFrames(Window w, int count)
    {
        for (int i = 0; i < count; i++)
        {
            w.UpdateLayout();
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            System.Threading.Thread.Sleep(25);
        }
    }
}

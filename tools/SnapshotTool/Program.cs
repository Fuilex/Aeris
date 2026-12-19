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

        // Create WPF Application with Aeris's exact ResourceDictionaries
        var app = new System.Windows.Application();
        string baseDir = AppContext.BaseDirectory;
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Aeris;component/DesignSystem/Tokens.xaml", UriKind.Relative) });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Aeris;component/DesignSystem/ModeIcons.xaml", UriKind.Relative) });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Aeris;component/DesignSystem/LiquidGlassStyles.xaml", UriKind.Relative) });

        SpringScheduler.ReduceMotionOverride = true; // Instant settle for crisp snapshots

        var manager = new AirPodsManager(isDemoMode: true);
        manager.Settings.Language = "ru";
        manager.Settings.Theme = AppThemePreference.Dark;
        manager.Settings.EnableTransparency = true;
        Loc.Current.Language = "ru";
        ThemeService.Apply(AppThemePreference.Dark, true, 0.85);

        var win = new MainWindow(manager, () => null, () => { });
        win.Width = 438;
        win.Height = 712;
        win.ShowActivated = false;
        win.WindowStartupLocation = WindowStartupLocation.Manual;
        win.Left = -3000;
        win.Top = -3000;
        win.Show();
        PumpFrames(win, 5);

        // Ensure clean clipped window rect matching actual window bounds (no negative-X visualbrush shift)
        void CaptureWindow(FrameworkElement root, string fileName, bool isDark)
        {
            PumpFrames(win, 6);
            int w = (int)Math.Ceiling(root.ActualWidth);
            int h = (int)Math.Ceiling(root.ActualHeight);
            if (w <= 0 || h <= 0) return;

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var bg = isDark
                    ? new LinearGradientBrush(Color.FromRgb(0x28, 0x33, 0x4A), Color.FromRgb(0x11, 0x13, 0x1C), 45)
                    : new LinearGradientBrush(Color.FromRgb(0xDC, 0xE6, 0xF5), Color.FromRgb(0xF0, 0xEC, 0xE4), 45);
                dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));

                var blob1 = new RadialGradientBrush(Color.FromArgb(isDark ? (byte)0x55 : (byte)0x66, 0x4A, 0x7E, 0xD0), Colors.Transparent);
                dc.DrawEllipse(blob1, null, new Point(w * 0.25, h * 0.30), w * 0.45, h * 0.30);
                var blob2 = new RadialGradientBrush(Color.FromArgb(isDark ? (byte)0x40 : (byte)0x50, 0x6A, 0xA8, 0x90), Colors.Transparent);
                dc.DrawEllipse(blob2, null, new Point(w * 0.78, h * 0.72), w * 0.42, h * 0.28);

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

        // 1. Dark Mode - AirPods Pro 2 USB-C (RU)
        manager.SelectDemoPreset(0);
        CaptureWindow((FrameworkElement)win.Content, "01_dark_pro2_ru.png", true);

        // 2. Light Mode - AirPods Pro 2 USB-C (RU)
        manager.Settings.Theme = AppThemePreference.Light;
        win.ApplyCurrentThemeAndBackdrop();
        CaptureWindow((FrameworkElement)win.Content, "02_light_pro2_ru.png", false);

        // 3. Dark Mode - AirPods Max (Midnight)
        manager.Settings.Theme = AppThemePreference.Dark;
        manager.SelectDemoPreset(3);
        win.ApplyCurrentThemeAndBackdrop();
        CaptureWindow((FrameworkElement)win.Content, "03_dark_max_midnight.png", true);

        // 4. Light Mode - AirPods 4 ANC (missing live case battery, showing last-known time!)
        manager.Settings.Theme = AppThemePreference.Light;
        manager.SelectDemoPreset(1);
        win.ApplyCurrentThemeAndBackdrop();
        CaptureWindow((FrameworkElement)win.Content, "04_light_airpods4_anc.png", false);

        // 5. Dark Mode - AirPods Pro 2 with Tier 2 driver absent (honest Tier 1 notice)
        manager.Settings.Theme = AppThemePreference.Dark;
        manager.SelectDemoPreset(0);
        manager.ToggleDemoDriver();
        win.ApplyCurrentThemeAndBackdrop();
        CaptureWindow((FrameworkElement)win.Content, "05_dark_tier1_notice.png", true);
        manager.ToggleDemoDriver();

        // 6. Disconnected State (Dark)
        _ = manager.ConnectOrOpenSettingsAsync();
        win.ApplyCurrentThemeAndBackdrop();
        CaptureWindow((FrameworkElement)win.Content, "06_dark_disconnected.png", true);
        _ = manager.ConnectOrOpenSettingsAsync();

        // 7. Settings View (Russian, Dark) — settled state
        manager.Settings.ReduceMotion = true;
        win.ApplyCurrentThemeAndBackdrop();
        win.NavigateToSettings(true);
        CaptureWindow((FrameworkElement)win.Content, "07_settings_ru_dark.png", true);
        manager.Settings.ReduceMotion = false;

        // 8. Connection Popup Card (Dark)
        var popup = new ConnectionPopupWindow();
        popup.Left = -3000;
        popup.Top = -3000;
        popup.ShowForDevice(manager.CurrentState, manager.AssetManager, AppThemePreference.Dark, true, 0.85);
        PumpFrames(popup, 8);
        CaptureWindow((FrameworkElement)popup.Content, "08_connection_popup_dark.png", true);

        popup.Close();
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

using System.Windows;

namespace Aeris.Setup;

public partial class App : System.Windows.Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool isUninstall = e.Args.Any(a =>
            string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "/uninstall", StringComparison.OrdinalIgnoreCase));

        bool isSilent = e.Args.Any(a =>
            string.Equals(a, "/VERYSILENT", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "/SILENT", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase));

        if (isSilent)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = 0;
            try
            {
                if (isUninstall)
                {
                    await SetupEngine.UninstallAsync((_, _) => { });
                }
                else
                {
                    var opts = new InstallOptions
                    {
                        InstallDir = SetupEngine.GetDefaultInstallDir(),
                        CreateDesktopShortcut = false,
                        AutoStart = false
                    };
                    var result = await SetupEngine.InstallAsync(opts, (_, _, _) => { });
                    code = result.Success ? 0 : 1;
                }
            }
            catch
            {
                code = 1;
            }
            Shutdown(code);
            return;
        }

        int exportIdx = Array.FindIndex(e.Args, a => string.Equals(a, "--export-docs-frames", StringComparison.OrdinalIgnoreCase));
        if (exportIdx >= 0 && exportIdx + 1 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            string outDir = e.Args[exportIdx + 1];
            try
            {
                var exportWin = new MainWindow(isUninstallMode: false, explicitFramesDir: null, isDocsExport: true)
                {
                    ShowInTaskbar = false,
                    Left = -2400,
                    Top = 80
                };
                exportWin.Show();
                exportWin.ExportDocsFrames(outDir);
                exportWin.Close();
                Shutdown(0);
            }
            catch
            {
                Shutdown(1);
            }
            return;
        }

        string? framesDir = null;
        int framesIdx = Array.FindIndex(e.Args, a => string.Equals(a, "--frames-dir", StringComparison.OrdinalIgnoreCase));
        if (framesIdx >= 0 && framesIdx + 1 < e.Args.Length)
            framesDir = e.Args[framesIdx + 1];

        var win = new MainWindow(isUninstall, framesDir);
        MainWindow = win;
        win.Show();
    }
}

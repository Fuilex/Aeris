using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace Aeris.Setup;

public sealed class InstallOptions
{
    public required string InstallDir { get; init; }
    public bool CreateDesktopShortcut { get; init; }
    public bool AutoStart { get; init; }
    public bool IsEnglish { get; init; }
}

public sealed record InstallResult(bool Success, bool RestartRequired, string? ErrorMessage);

public static class SetupEngine
{
    public const string AppVersion = "3.0.0";
    public const string UsbIpInstallerName = "USBip-0.9.8.1-x64.exe";
    public const string UsbIpExpectedSha256 = "38cad6d4432b52d5bb9409d9ad03b72fdffc4ada4cd3a48fbeca1a2752a8518a";
    private const string PayloadResourceName = "Aeris.Setup.payload.zip";

    private const string UninstallRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Aeris";
    private const string SetupRegPath = @"SOFTWARE\Aeris\Setup";
    private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool HasEmbeddedPayload =>
        Assembly.GetExecutingAssembly().GetManifestResourceInfo(PayloadResourceName) is not null;

    public static string GetDefaultInstallDir()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(SetupRegPath, false);
            if (key?.GetValue("InstallDir") is string existing && !string.IsNullOrWhiteSpace(existing))
                return existing;
        }
        catch { }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Aeris");
    }

    public static bool IsUsbIpCurrent()
    {
        string usbipExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "USBip", "usbip.exe");
        if (!File.Exists(usbipExe))
            return false;

        try
        {
            var vi = FileVersionInfo.GetVersionInfo(usbipExe);
            return (vi.FileMajorPart > 0) ||
                   (vi.FileMajorPart == 0 && vi.FileMinorPart > 9) ||
                   (vi.FileMajorPart == 0 && vi.FileMinorPart == 9 && vi.FileBuildPart >= 8);
        }
        catch
        {
            return false;
        }
    }

    public static async Task<InstallResult> InstallAsync(
        InstallOptions opts,
        Action<double, int, string> reportProgress)
    {
        bool en = opts.IsEnglish;
        string T(string ru, string eng) => en ? eng : ru;

        string installDir = Path.GetFullPath(opts.InstallDir);
        string serviceExe = Path.Combine(installDir, "service", "Aeris.Service.exe");
        string appExe = Path.Combine(installDir, "Aeris.exe");
        string uninstallerExe = Path.Combine(installDir, "Aeris-Uninstall.exe");
        string? tempUsbIpPath = null;
        bool restartRequired = false;

        try
        {
            if (!HasEmbeddedPayload)
                return new InstallResult(false, false, T(
                    "Внутренний пакет установки не найден. Пересоберите установщик через build.ps1.",
                    "Embedded setup payload is missing. Rebuild the installer via build.ps1."));

            // Phase 0: Stop existing Aeris & Service safely
            reportProgress(6, 0, T("Остановка предыдущей версии Aeris…", "Stopping previous Aeris instance…"));
            await RunProcessAsync("taskkill.exe", "/F /IM Aeris.exe", 8000);

            string existingService = File.Exists(serviceExe)
                ? serviceExe
                : Path.Combine(GetDefaultInstallDir(), "service", "Aeris.Service.exe");
            if (File.Exists(existingService))
            {
                await RunProcessAsync(existingService, "--stop", 20000);
            }

            await Task.Delay(350);

            // Phase 1: Extract embedded payload.zip with smooth byte-weighted progress
            reportProgress(12, 1, T("Распаковка файлов Aeris…", "Extracting Aeris files…"));
            Directory.CreateDirectory(installDir);

            long totalBytesExtracted = 0;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName)!)
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                long totalZipBytes = Math.Max(1L, zip.Entries.Sum(e => e.Length));
                int totalEntries = Math.Max(1, zip.Entries.Count);
                int done = 0;
                double lastReportedPct = 12.0;

                foreach (var entry in zip.Entries)
                {
                    done++;
                    if (string.IsNullOrEmpty(entry.Name))
                        continue;

                    string entryKey = entry.FullName.Replace('\\', '/').TrimStart('/');
                    string targetPath;

                    if (entryKey.Equals($"deps/{UsbIpInstallerName}", StringComparison.OrdinalIgnoreCase))
                    {
                        tempUsbIpPath = Path.Combine(Path.GetTempPath(), $"Aeris_{Guid.NewGuid():N}_{UsbIpInstallerName}");
                        targetPath = tempUsbIpPath;
                    }
                    else
                    {
                        targetPath = Path.GetFullPath(Path.Combine(installDir, entryKey.Replace('/', Path.DirectorySeparatorChar)));
                        if (!targetPath.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
                            continue;
                    }

                    string? parent = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(parent))
                        Directory.CreateDirectory(parent);

                    await ExtractEntryWithRetryAsync(entry, targetPath);
                    totalBytesExtracted += entry.Length;

                    double pct = 12.0 + Math.Clamp(totalBytesExtracted / (double)totalZipBytes, 0.0, 1.0) * 50.0;
                    if (pct - lastReportedPct >= 0.8 || done == totalEntries)
                    {
                        lastReportedPct = pct;
                        reportProgress(pct, 1, T("Распаковка файлов Aeris…", "Extracting Aeris files…"));
                    }
                }
            }

            // Copy self as Liquid Glass uninstaller
            string? selfExe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(selfExe) && File.Exists(selfExe) &&
                !string.Equals(Path.GetFullPath(selfExe), Path.GetFullPath(uninstallerExe), StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.Copy(selfExe, uninstallerExe, overwrite: true);
                }
                catch { }
            }

            // Phase 2: Verify & install signed usbip-win2 0.9.8.1 if needed
            reportProgress(64, 2, T("Проверка подписанного компонента usbip-win2 0.9.8.1…", "Verifying signed usbip-win2 0.9.8.1…"));
            if (!IsUsbIpCurrent())
            {
                if (string.IsNullOrEmpty(tempUsbIpPath) || !File.Exists(tempUsbIpPath))
                {
                    return new InstallResult(false, false, T(
                        "Компонент usbip-win2 0.9.8.1 отсутствует в пакете установки.",
                        "Signed usbip-win2 0.9.8.1 package is missing from installer."));
                }

                string actualHash = await ComputeSha256HexAsync(tempUsbIpPath);
                if (!string.Equals(actualHash, UsbIpExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return new InstallResult(false, false, T(
                        "Ошибка проверки целостности (SHA-256) пакета usbip-win2 0.9.8.1. Установка прервана; Bluetooth не изменён.",
                        "Integrity check (SHA-256) failed for usbip-win2 0.9.8.1. Setup aborted; Bluetooth unchanged."));
                }

                reportProgress(70, 2, T("Установка подписанного драйвера usbip-win2 0.9.8.1…", "Installing signed usbip-win2 0.9.8.1…"));
                int usbipCode = await RunProcessAsync(
                    tempUsbIpPath,
                    "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /MERGETASKS=\"!desktopicon\"",
                    180000);

                if (usbipCode != 0)
                {
                    return new InstallResult(false, false, T(
                        $"Не удалось установить подписанный компонент usbip-win2 (код {usbipCode}). Адаптер Bluetooth не изменён.",
                        $"Failed to install signed usbip-win2 component (exit code {usbipCode}). Bluetooth adapter unchanged."));
                }

                restartRequired = true;
                using var setupKey = Registry.LocalMachine.CreateSubKey(SetupRegPath);
                setupKey.SetValue("UsbipInstalledByAeris", 1, RegistryValueKind.DWord);
            }

            // Phase 3: Register AerisService with automatic safety rollback
            reportProgress(82, 3, T("Регистрация службы AerisService…", "Registering AerisService background service…"));
            string installArgs = restartRequired ? "--install --no-start" : "--install";
            int svcCode = await RunProcessAsync(serviceExe, installArgs, 60000);
            if (svcCode != 0)
            {
                await RunProcessAsync(serviceExe, "--uninstall", 30000);
                await RunProcessAsync(serviceExe, "--restore-native", 30000);
                return new InstallResult(false, false, T(
                    $"Не удалось настроить службу AerisService (код {svcCode}). Выполнен автоматический откат на штатный драйвер Bluetooth.",
                    $"Failed to configure AerisService (exit code {svcCode}). Automatic rollback to the native Bluetooth driver completed."));
            }

            if (!restartRequired)
            {
                reportProgress(88, 3, T("Запуск службы управления AirPods…", "Starting AirPods control service…"));
                await WaitForServiceReadyAsync(TimeSpan.FromSeconds(5));
            }

            // Phase 4: Shortcuts, Autostart & Windows Uninstall registration
            reportProgress(93, 4, T("Создание ярлыков и регистрация в Windows…", "Creating shortcuts and registering in Windows…"));

            string startMenuDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                "Aeris");
            Directory.CreateDirectory(startMenuDir);

            ShellShortcutHelper.CreateShortcut(
                Path.Combine(startMenuDir, "Aeris.lnk"),
                appExe,
                "Aeris — AirPods Companion for Windows 11");

            string recoveryExe = Path.Combine(installDir, "service", "Aeris.Recovery.exe");
            if (File.Exists(recoveryExe))
            {
                string recoveryName = en ? "Restore Bluetooth Driver (Aeris).lnk" : "Восстановление Bluetooth (Aeris).lnk";
                ShellShortcutHelper.CreateShortcut(
                    Path.Combine(startMenuDir, recoveryName),
                    recoveryExe,
                    T("Восстановление штатного драйвера Bluetooth", "Restore native Windows Bluetooth driver"));
            }

            if (opts.CreateDesktopShortcut)
            {
                string desktopLink = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                    "Aeris.lnk");
                ShellShortcutHelper.CreateShortcut(desktopLink, appExe, "Aeris");
            }

            if (opts.AutoStart)
            {
                try
                {
                    using var runKey = Registry.CurrentUser.CreateSubKey(RunRegPath);
                    runKey.SetValue("Aeris", $"\"{appExe}\" --minimized", RegistryValueKind.String);
                }
                catch { }
            }

            using (var setupKey = Registry.LocalMachine.CreateSubKey(SetupRegPath))
            {
                setupKey.SetValue("InstallDir", installDir, RegistryValueKind.String);
                setupKey.SetValue("Version", AppVersion, RegistryValueKind.String);
            }

            using (var uninstKey = Registry.LocalMachine.CreateSubKey(UninstallRegPath))
            {
                uninstKey.SetValue("DisplayName", "Aeris", RegistryValueKind.String);
                uninstKey.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
                uninstKey.SetValue("Publisher", "Aeris", RegistryValueKind.String);
                uninstKey.SetValue("InstallLocation", installDir, RegistryValueKind.String);
                uninstKey.SetValue("DisplayIcon", $"\"{appExe}\",0", RegistryValueKind.String);
                uninstKey.SetValue("UninstallString", $"\"{uninstallerExe}\" --uninstall", RegistryValueKind.String);
                uninstKey.SetValue("QuietUninstallString", $"\"{uninstallerExe}\" --uninstall --silent", RegistryValueKind.String);
                uninstKey.SetValue("NoModify", 1, RegistryValueKind.DWord);
                uninstKey.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                uninstKey.SetValue("EstimatedSize", (int)Math.Max(1024, totalBytesExtracted / 1024), RegistryValueKind.DWord);
            }

            reportProgress(100, 5, T("Установка успешно завершена!", "Installation completed successfully!"));
            return new InstallResult(true, restartRequired, null);
        }
        catch (Exception ex)
        {
            return new InstallResult(false, false, ex.Message);
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempUsbIpPath))
            {
                try { File.Delete(tempUsbIpPath); } catch { }
            }
        }
    }

    public static async Task<string?> UninstallAsync(Action<double, string> reportProgress, bool isEnglish = false)
    {
        string T(string ru, string eng) => isEnglish ? eng : ru;
        string installDir = GetDefaultInstallDir();
        string serviceExe = Path.Combine(installDir, "service", "Aeris.Service.exe");

        try
        {
            reportProgress(12, T("Закрытие Aeris…", "Closing Aeris…"));
            await RunProcessAsync("taskkill.exe", "/F /IM Aeris.exe", 8000);

            reportProgress(30, T("Удаление службы и возврат штатного драйвера Bluetooth…", "Removing service and restoring native Bluetooth driver…"));
            if (File.Exists(serviceExe))
            {
                int code = await RunProcessAsync(serviceExe, "--uninstall", 45000);
                if (code != 0)
                    await RunProcessAsync(serviceExe, "--restore-native", 45000);
            }

            reportProgress(58, T("Проверка компонента usbip-win2…", "Checking usbip-win2 component…"));
            bool removeUsbIp = false;
            try
            {
                using var sk = Registry.LocalMachine.OpenSubKey(SetupRegPath, false);
                if (sk?.GetValue("UsbipInstalledByAeris") is int v && v == 1)
                    removeUsbIp = true;
            }
            catch { }

            if (removeUsbIp && TryFindUsbIpUninstall(out string? usbipUninst) && !string.IsNullOrWhiteSpace(usbipUninst))
            {
                reportProgress(68, T("Удаление usbip-win2…", "Removing usbip-win2…"));
                string cleanPath = usbipUninst.Trim('"');
                if (File.Exists(cleanPath))
                    await RunProcessAsync(cleanPath, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", 120000);
            }

            if (File.Exists(serviceExe))
            {
                reportProgress(80, T("Переподключение адаптера Bluetooth…", "Re-enumerating Bluetooth adapter…"));
                await RunProcessAsync(serviceExe, "--replug", 20000);
            }

            reportProgress(90, T("Очистка ярлыков и записей реестра…", "Cleaning up shortcuts and registry entries…"));

            try
            {
                string startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Aeris");
                if (Directory.Exists(startMenuDir))
                    Directory.Delete(startMenuDir, recursive: true);
            }
            catch { }

            try
            {
                string desktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "Aeris.lnk");
                if (File.Exists(desktopLink)) File.Delete(desktopLink);
            }
            catch { }

            try
            {
                using var runKey = Registry.CurrentUser.OpenSubKey(RunRegPath, true);
                runKey?.DeleteValue("Aeris", throwOnMissingValue: false);
            }
            catch { }

            try { Registry.LocalMachine.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false); } catch { }
            try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Aeris", throwOnMissingSubKey: false); } catch { }

            // Delete everything inside installDir except currently running uninstaller, then schedule self-cleanup
            if (Directory.Exists(installDir))
            {
                string selfPath = Path.GetFullPath(Environment.ProcessPath ?? string.Empty);
                foreach (string file in Directory.EnumerateFiles(installDir, "*", SearchOption.AllDirectories))
                {
                    if (string.Equals(Path.GetFullPath(file), selfPath, StringComparison.OrdinalIgnoreCase))
                        continue;
                    try { File.Delete(file); } catch { }
                }
                ScheduleSelfCleanup(installDir);
            }

            reportProgress(100, T("Aeris удалён. Исходный драйвер Bluetooth восстановлен.", "Aeris removed. Original Bluetooth driver restored."));
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static async Task WaitForServiceReadyAsync(TimeSpan maxWait)
    {
        var deadline = DateTime.UtcNow + maxWait;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", "Aeris.Service", System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
                await pipe.ConnectAsync(350);
                pipe.ReadMode = System.IO.Pipes.PipeTransmissionMode.Message;
                byte[] buf = new byte[64];
                using var readCts = new CancellationTokenSource(500);
                int n = await pipe.ReadAsync(buf, readCts.Token);
                if (n >= 2 && buf[0] == 0x20 && buf[1] == 1)
                {
                    // Service reported Running — give Windows 350 ms for the virtual BT radio to register
                    await Task.Delay(350);
                    return;
                }
            }
            catch
            {
                // Pipe not ready yet
            }
            await Task.Delay(250);
        }
    }

    public static void LaunchAerisDeElevated(string installDir, string arguments = "")
    {
        string exe = Path.Combine(installDir, "Aeris.exe");
        if (!File.Exists(exe)) return;

        // 1. Official Windows de-elevation: invoke ShellExecute inside the user's non-elevated desktop explorer.exe
        //    so Aeris starts with the exact standard-user token, environment, and working directory as a desktop click.
        if (TryLaunchViaDesktopShell(exe, installDir, arguments))
            return;

        // 2. Fallback: delegate through explorer.exe / direct start
        try
        {
            if (string.IsNullOrWhiteSpace(arguments))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"")
                {
                    UseShellExecute = true,
                    WorkingDirectory = installDir
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo(exe, arguments)
                {
                    UseShellExecute = true,
                    WorkingDirectory = installDir
                });
            }
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe, arguments)
                {
                    UseShellExecute = true,
                    WorkingDirectory = installDir
                });
            }
            catch { }
        }
    }

    private static bool TryLaunchViaDesktopShell(string exePath, string workingDir, string arguments)
    {
        try
        {
            // ShellWindows CLSID {9BA05972-F6A8-11CF-A442-00A0C90A8F39}
            Type? shellWindowsType = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));
            if (shellWindowsType is null) return false;

            object? shellWindowsObj = Activator.CreateInstance(shellWindowsType);
            if (shellWindowsObj is null) return false;

            try
            {
                dynamic shellWindows = shellWindowsObj;
                object empty = 0;
                int hwnd = 0;
                // SWC_DESKTOP = 8, SWFO_NEEDDISPATCH = 1
                object? desktopObj = shellWindows.FindWindowSW(ref empty, ref empty, 8, out hwnd, 1);
                if (desktopObj is null) return false;

                var sp = desktopObj as IServiceProviderCom;
                if (sp is null) return false;

                Guid sidTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
                Guid iidShellBrowser = new("000214E2-0000-0000-C000-000000000046");
                if (sp.QueryService(ref sidTopLevelBrowser, ref iidShellBrowser, out object browserObj) != 0 || browserObj is not IShellBrowserCom browser)
                    return false;

                if (browser.QueryActiveShellView(out IShellViewCom shellView) != 0 || shellView is null)
                    return false;

                Guid iidDispatch = new("00020400-0000-0000-C000-000000000046");
                // SVGIO_BACKGROUND = 0
                if (shellView.GetItemObject(0, ref iidDispatch, out object folderViewObj) != 0 || folderViewObj is null)
                    return false;

                dynamic folderView = folderViewObj;
                dynamic shellApp = folderView.Application;
                shellApp.ShellExecute(exePath, arguments ?? string.Empty, workingDir, "open", 1);
                return true;
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.ReleaseComObject(shellWindowsObj);
            }
        }
        catch
        {
            return false;
        }
    }

    [System.Runtime.InteropServices.ComImport]
    [System.Runtime.InteropServices.Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    [System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProviderCom
    {
        [System.Runtime.InteropServices.PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.IUnknown)] out object ppvObject);
    }

    [System.Runtime.InteropServices.ComImport]
    [System.Runtime.InteropServices.Guid("000214E2-0000-0000-C000-000000000046")]
    [System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowserCom
    {
        [System.Runtime.InteropServices.PreserveSig] int GetWindow(out IntPtr phwnd);
        [System.Runtime.InteropServices.PreserveSig] int ContextSensitiveHelp(int fEnterMode);
        [System.Runtime.InteropServices.PreserveSig] int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
        [System.Runtime.InteropServices.PreserveSig] int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
        [System.Runtime.InteropServices.PreserveSig] int RemoveMenusSB(IntPtr hmenuShared);
        [System.Runtime.InteropServices.PreserveSig] int SetStatusTextSB(IntPtr pszStatusText);
        [System.Runtime.InteropServices.PreserveSig] int EnableModelessSB(int fEnable);
        [System.Runtime.InteropServices.PreserveSig] int TranslateAcceleratorSB(IntPtr lpmsg, ushort wID);
        [System.Runtime.InteropServices.PreserveSig] int BrowseObject(IntPtr pidl, uint wFlags);
        [System.Runtime.InteropServices.PreserveSig] int GetViewStateStream(uint grfMode, out IntPtr ppStrm);
        [System.Runtime.InteropServices.PreserveSig] int GetControlWindow(uint id, out IntPtr lphwnd);
        [System.Runtime.InteropServices.PreserveSig] int SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);
        [System.Runtime.InteropServices.PreserveSig] int QueryActiveShellView(out IShellViewCom ppshv);
    }

    [System.Runtime.InteropServices.ComImport]
    [System.Runtime.InteropServices.Guid("000214E3-0000-0000-C000-000000000046")]
    [System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellViewCom
    {
        [System.Runtime.InteropServices.PreserveSig] int GetWindow(out IntPtr phwnd);
        [System.Runtime.InteropServices.PreserveSig] int ContextSensitiveHelp(int fEnterMode);
        [System.Runtime.InteropServices.PreserveSig] int TranslateAccelerator(IntPtr pmsg);
        [System.Runtime.InteropServices.PreserveSig] int EnableModeless(int fEnable);
        [System.Runtime.InteropServices.PreserveSig] int UIActivate(uint uState);
        [System.Runtime.InteropServices.PreserveSig] int Refresh();
        [System.Runtime.InteropServices.PreserveSig] int CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, out IntPtr phWnd);
        [System.Runtime.InteropServices.PreserveSig] int DestroyViewWindow();
        [System.Runtime.InteropServices.PreserveSig] int GetCurrentInfo(IntPtr pfs);
        [System.Runtime.InteropServices.PreserveSig] int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
        [System.Runtime.InteropServices.PreserveSig] int SaveViewState();
        [System.Runtime.InteropServices.PreserveSig] int SelectItem(IntPtr pidlItem, uint uFlags);
        [System.Runtime.InteropServices.PreserveSig] int GetItemObject(uint uItem, ref Guid riid, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.IUnknown)] out object ppv);
    }

    public static void InitiateReboot()
    {
        try
        {
            Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch { }
    }

    private static void ScheduleSelfCleanup(string installDir)
    {
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"{installDir}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch { }
    }

    private static bool TryFindUsbIpUninstall(out string? uninstallCmd)
    {
        uninstallCmd = null;
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", false);
            if (root is null) return false;
            foreach (string sub in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(sub, false);
                if (key?.GetValue("DisplayName") is string name && name.Contains("USBip", StringComparison.OrdinalIgnoreCase))
                {
                    if (key.GetValue("UninstallString") is string cmd && !string.IsNullOrWhiteSpace(cmd))
                    {
                        uninstallCmd = cmd;
                        return true;
                    }
                }
            }
        }
        catch { }
        return false;
    }

    private static async Task ExtractEntryWithRetryAsync(ZipArchiveEntry entry, string targetPath)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var src = entry.Open();
                using var dst = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                await src.CopyToAsync(dst);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                await Task.Delay(250 * (attempt + 1));
            }
        }
    }

    private static async Task<string> ComputeSha256HexAsync(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        byte[] hash = await SHA256.HashDataAsync(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<int> RunProcessAsync(string fileName, string arguments, int timeoutMs)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                }
            };
            proc.Start();
            using var cts = new CancellationTokenSource(timeoutMs);
            await proc.WaitForExitAsync(cts.Token);
            return proc.ExitCode;
        }
        catch
        {
            return -1;
        }
    }
}

// Aeris 2.0 — Standalone Bluetooth Recovery Utility.
// Stops AerisService, restores the original native Windows Bluetooth driver, optionally re-plugs the USB port,
// and verifies the adapter state. Licensed under GNU GPL-3.0.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;

namespace Aeris.Recovery;

internal static class Program
{
    private const string ServiceName = "AerisService";

    private const uint MbOk = 0x00000000;
    private const uint MbYesNo = 0x00000004;
    private const uint MbIconError = 0x00000010;
    private const uint MbIconQuestion = 0x00000020;
    private const uint MbIconWarning = 0x00000030;
    private const uint MbIconInformation = 0x00000040;
    private const int IdYes = 6;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    private static bool IsRu => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);

    [STAThread]
    private static int Main(string[] args)
    {
        bool silent = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        bool skipConfirm = silent || args.Any(a => a.Equals("--yes", StringComparison.OrdinalIgnoreCase));

        string? serviceExe = FindServiceExe();
        if (serviceExe is null)
        {
            ShowMessage(
                IsRu
                    ? "Не найден компонент Aeris.Service.exe.\nУбедитесь, что утилита запускается из установленной папки Aeris."
                    : "Aeris.Service.exe was not found.\nMake sure this utility is run from the installed Aeris directory.",
                IsRu ? "Восстановление Bluetooth — Aeris" : "Aeris Bluetooth Recovery",
                MbOk | MbIconError,
                silent);
            return 2;
        }

        string? backupSummary = ReadBackupSummary();

        if (!skipConfirm)
        {
            string prompt = IsRu
                ? $"Эта утилита остановит службу AerisService и вернёт ваш Bluetooth-адаптер на исходный системный драйвер Windows.\n\n{backupSummary}Продолжить восстановление?"
                : $"This utility will stop AerisService and restore your Bluetooth adapter to its original native Windows driver.\n\n{backupSummary}Continue?";
            int choice = MessageBoxW(
                IntPtr.Zero,
                prompt,
                IsRu ? "Восстановление Bluetooth — Aeris" : "Aeris Bluetooth Recovery",
                MbYesNo | MbIconQuestion);
            if (choice != IdYes)
            {
                return 0;
            }
        }

        var log = new StringBuilder();
        bool ok = true;

        // 1. Stop AerisService cleanly (with keepAdapter=false so OnStop also triggers native restore).
        try
        {
            using var sc = new ServiceController(ServiceName);
            if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending)
            {
                sc.Stop();
            }
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            log.AppendLine(IsRu ? "• Служба AerisService остановлена." : "• AerisService stopped.");
        }
        catch (InvalidOperationException)
        {
            log.AppendLine(IsRu ? "• Служба AerisService не установлена." : "• AerisService is not installed.");
        }
        catch (Exception ex)
        {
            log.AppendLine(IsRu ? $"• Не удалось остановить службу: {ex.Message}" : $"• Could not stop service: {ex.Message}");
        }

        // 2. Explicitly restore native Bluetooth driver for every adapter Aeris touched.
        (int restoreExit, string restoreOut) = RunTool(serviceExe, "--restore-native", 45_000);
        if (restoreExit == 0)
        {
            log.AppendLine(IsRu ? "• Исходный драйвер Bluetooth восстановлен." : "• Native Bluetooth driver restored.");
        }
        else
        {
            ok = false;
            log.AppendLine(IsRu
                ? $"• Ошибка восстановления драйвера (код {restoreExit}). {restoreOut}"
                : $"• Driver restore reported code {restoreExit}. {restoreOut}");
        }

        // 3. Re-plug USB port if needed so Windows starts the native driver cleanly.
        (int replugExit, _) = RunTool(serviceExe, "--replug", 20_000);
        if (replugExit == 0)
        {
            log.AppendLine(IsRu ? "• Порт Bluetooth-адаптера перезапущен." : "• Bluetooth adapter USB port cycled.");
        }

        // 4. Query final status.
        (_, string statusOut) = RunTool(serviceExe, "--status", 15_000);
        if (!string.IsNullOrWhiteSpace(statusOut))
        {
            log.AppendLine();
            log.AppendLine(statusOut.Trim());
        }

        string title = IsRu ? "Восстановление Bluetooth — Aeris" : "Aeris Bluetooth Recovery";
        string header = ok
            ? (IsRu ? "Восстановление завершено успешно." : "Recovery completed successfully.")
            : (IsRu ? "Восстановление завершено с предупреждениями. Если Bluetooth не появился, перезагрузите ПК." : "Recovery finished with warnings. If Bluetooth does not appear, please restart your PC.");

        ShowMessage($"{header}\n\n{log}", title, MbOk | (ok ? MbIconInformation : MbIconWarning), silent);
        return ok ? 0 : 1;
    }

    private static void ShowMessage(string text, string caption, uint flags, bool silent)
    {
        if (!silent)
        {
            MessageBoxW(IntPtr.Zero, text, caption, flags);
        }
    }

    private static string? FindServiceExe()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "Aeris.Service.exe"),
            Path.Combine(baseDir, "service", "Aeris.Service.exe"),
            Path.Combine(Directory.GetParent(baseDir.TrimEnd(Path.DirectorySeparatorChar))?.FullName ?? baseDir, "service", "Aeris.Service.exe")
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string ReadBackupSummary()
    {
        try
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Aeris", "original-adapter.json");
            if (!File.Exists(path))
            {
                return string.Empty;
            }
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            string name = root.TryGetProperty("FriendlyName", out var n) ? n.GetString() ?? "" : "";
            string inf = root.TryGetProperty("InfName", out var i) ? i.GetString() ?? "" : "";
            string ver = root.TryGetProperty("DriverVersion", out var v) ? v.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }
            return IsRu
                ? $"Сохранённый адаптер: {name}\nИсходный драйвер: {inf} ({ver})\n\n"
                : $"Saved adapter: {name}\nOriginal driver: {inf} ({ver})\n\n";
        }
        catch
        {
            return string.Empty;
        }
    }

    private static (int ExitCode, string Output) RunTool(string exe, string arguments, int timeoutMs)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (proc is null)
            {
                return (-1, string.Empty);
            }
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(); } catch { }
                return (-2, "timeout");
            }
            return (proc.ExitCode, (stdout + "\n" + stderr).Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}

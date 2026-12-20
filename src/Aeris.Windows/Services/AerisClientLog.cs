using System.IO;

namespace Aeris.Windows.Services;

/// <summary>
/// Lightweight rolling client diagnostic log (%LOCALAPPDATA%\Aeris\app.log, capped at 64 KB)
/// for tracing startup, service pipe status, and AAP channel lifecycle.
/// </summary>
public static class AerisClientLog
{
    private const long MaxLogBytes = 64 * 1024;
    private static readonly object Gate = new();
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Aeris",
        "app.log");

    public static void Info(string category, string message)
    {
        try
        {
            lock (Gate)
            {
                string? dir = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxLogBytes)
                {
                    string prev = LogPath + ".1";
                    try { File.Delete(prev); } catch { }
                    try { File.Move(LogPath, prev); } catch { }
                }

                string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{category}] {message}{Environment.NewLine}";
                File.AppendAllText(LogPath, line);
            }
        }
        catch
        {
            // Never affect runtime behavior on log I/O failure.
        }
    }
}

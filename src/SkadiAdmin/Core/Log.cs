using System.IO;

namespace SkadiAdmin;

public static class Log
{
    private static readonly string LogPath =
        Path.Combine(ConfigService.DataDir, "skadi.log");
    private static readonly object LockObj = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (LockObj)
            {
                Directory.CreateDirectory(ConfigService.DataDir);
                File.AppendAllText(LogPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Лог не должен ронять приложение.
        }
    }
}

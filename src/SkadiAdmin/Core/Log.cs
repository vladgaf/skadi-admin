using System.IO;

namespace SkadiAdmin;

public static class Log
{
    private static readonly string LogPath =
        Path.Combine(ConfigService.DataDir, "skadi.log");
    private static readonly object LockObj = new();

    /// <summary>При превышении лимита оставляем вторую (свежую) половину файла.</summary>
    private const long MaxBytes = 1024 * 1024;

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
                TrimIfOversize();
                File.AppendAllText(LogPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Лог не должен ронять приложение.
        }
    }

    private static void TrimIfOversize()
    {
        var info = new FileInfo(LogPath);
        if (!info.Exists || info.Length <= MaxBytes)
            return;

        var bytes = File.ReadAllBytes(LogPath);
        var keep = bytes[^((int)(MaxBytes / 2))..];
        // Начинаем с границы строки, чтобы не было обрубка.
        var nl = Array.IndexOf(keep, (byte)'\n');
        if (nl >= 0 && nl < keep.Length - 1)
            keep = keep[(nl + 1)..];
        File.WriteAllBytes(LogPath, keep);
    }
}

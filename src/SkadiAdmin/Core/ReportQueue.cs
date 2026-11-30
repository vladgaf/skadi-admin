using System.IO;
using System.Text.Json;

namespace SkadiAdmin;

/// <summary>
/// Локальная очередь событий для отправки на учительский сервер (см. docs/03).
/// Пока сервера нет — события копятся в report-queue.jsonl, отправка
/// появится вместе с AgentClient.
/// </summary>
public static class ReportQueue
{
    private static readonly string QueuePath =
        Path.Combine(ConfigService.DataDir, "report-queue.jsonl");
    private static readonly object LockObj = new();

    public static void Enqueue(string eventType, string accessType, string role)
    {
        var entry = new
        {
            type = eventType,
            accessType,
            role,
            time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            configVersion = ConfigService.Config.ConfigVersion
        };

        try
        {
            lock (LockObj)
            {
                Directory.CreateDirectory(ConfigService.DataDir);
                File.AppendAllText(QueuePath,
                    JsonSerializer.Serialize(entry) + Environment.NewLine);
            }
        }
        catch (Exception ex)
        {
            Log.Error("ReportQueue: не удалось записать событие", ex);
        }
    }
}

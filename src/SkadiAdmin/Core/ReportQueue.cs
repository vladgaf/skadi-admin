using System.IO;
using System.Text.Json;

namespace SkadiAdmin;

/// <summary>
/// Очередь событий для учительского сервера: пишется в report-queue.jsonl,
/// сливается батчем через AgentClient при heartbeat. При offline копится.
/// </summary>
public static class ReportQueue
{
    private static readonly string QueuePath =
        Path.Combine(ConfigService.DataDir, "report-queue.jsonl");
    private static readonly object LockObj = new();

    public static void Enqueue(string type, object payload)
    {
        var entry = new { type, payload, time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };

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

    /// <summary>Забрать все события из очереди (для отправки батчем).</summary>
    public static List<JsonElement> Drain()
    {
        lock (LockObj)
        {
            var result = new List<JsonElement>();
            try
            {
                if (!File.Exists(QueuePath))
                    return result;

                foreach (var line in File.ReadAllLines(QueuePath))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var el = JsonDocument.Parse(line).RootElement;
                    result.Add(JsonSerializer.SerializeToElement(new
                    {
                        type = el.TryGetProperty("type", out var t) ? t.GetString() : "unknown",
                        payload = el.TryGetProperty("payload", out var p)
                            ? p.Clone() : JsonSerializer.SerializeToElement(new { })
                    }));
                }
                File.Delete(QueuePath);
            }
            catch (Exception ex)
            {
                Log.Error("ReportQueue: ошибка чтения очереди", ex);
            }
            return result;
        }
    }

    /// <summary>Вернуть события обратно, если отправка не удалась.</summary>
    public static void Restore(IEnumerable<JsonElement> events)
    {
        lock (LockObj)
        {
            try
            {
                Directory.CreateDirectory(ConfigService.DataDir);
                foreach (var ev in events)
                    File.AppendAllText(QueuePath, ev.GetRawText() + Environment.NewLine);
            }
            catch (Exception ex)
            {
                Log.Error("ReportQueue: ошибка возврата событий", ex);
            }
        }
    }
}

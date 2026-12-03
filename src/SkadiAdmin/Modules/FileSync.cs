using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace SkadiAdmin;

/// <summary>
/// Получение файлов от учителя: сервер сообщает о партии в /api/agents/config
/// (секция files), агент чистит папку «Материалы» на рабочем столе, качает файлы
/// с проверкой SHA-256, шлёт прогресс на сервер и показывает окно «Файлы отправлены».
/// </summary>
public static class FileSync
{
    private const int MaxAttempts = 3;

    private record FileEntry(string Name, long Size, string Sha256);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static string? _activeBatch;

    /// <summary>Вызывается из AgentClient.PullConfig, когда в конфиге есть секция files.</summary>
    public static void HandlePending(JsonElement files)
    {
        var batchId = files.GetProperty("batchId").GetString();
        if (string.IsNullOrEmpty(batchId) || batchId == _activeBatch)
            return; // эта партия уже скачивается

        var entries = files.GetProperty("files")
            .Deserialize<List<FileEntry>>(Json) ?? new List<FileEntry>();
        if (entries.Count == 0)
            return;

        var keepMaterials = files.TryGetProperty("keepMaterials", out var keep)
            && keep.GetBoolean();

        _activeBatch = batchId;
        _ = Task.Run(async () =>
        {
            try
            {
                await DownloadBatch(batchId, entries, keepMaterials);
            }
            finally
            {
                _activeBatch = null;
            }
        });
    }

    private static async Task DownloadBatch(
        string batchId, List<FileEntry> entries, bool keepMaterials)
    {
        var total = entries.Sum(e => e.Size);
        Log.Info($"FileSync: приём партии {batchId} ({entries.Count} файлов, {total} байт).");

        string materialsDir;
        try
        {
            materialsDir = PrepareMaterialsDir(keepMaterials);
        }
        catch (Exception ex)
        {
            Log.Error("FileSync: не удалось подготовить папку «Материалы»", ex);
            await Report(batchId, 0, total, "error");
            return;
        }

        long done = 0;
        foreach (var entry in entries)
        {
            if (entry.Name.EndsWith('/')) // пустая папка — просто создаём
            {
                Directory.CreateDirectory(LocalPath(materialsDir, entry.Name));
                continue;
            }

            var ok = false;
            for (var attempt = 1; attempt <= MaxAttempts && !ok; attempt++)
            {
                try
                {
                    await DownloadFile(batchId, entry, materialsDir,
                        async bytes => await Report(batchId, done + bytes, total, "downloading"));
                    await VerifyHash(entry, materialsDir);
                    ok = true;
                }
                catch (Exception ex)
                {
                    Log.Error($"FileSync: {entry.Name}, попытка {attempt}/{MaxAttempts}", ex);
                    if (attempt < MaxAttempts)
                        await Task.Delay(TimeSpan.FromSeconds(3));
                }
            }

            if (!ok)
            {
                Log.Error($"FileSync: партия {batchId} прервана на файле {entry.Name}.");
                await Report(batchId, done, total, "error");
                return;
            }

            done += entry.Size;
            await Report(batchId, done, total, "downloading");
        }

        await Report(batchId, done, total, "done");
        Log.Info($"FileSync: партия {batchId} получена.");
        ShowNotification();
    }

    /// <summary>Очищает (или создаёт) папку «Материалы» на рабочем столе.
    /// В режиме keep старое содержимое сохраняется — новые файлы просто добавляются.</summary>
    private static string PrepareMaterialsDir(bool keep)
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "Материалы");
        if (!keep && Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task DownloadFile(string batchId, FileEntry entry, string dir,
        Func<long, Task> onProgress)
    {
        var dest = LocalPath(dir, entry.Name);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        using var response = await AgentClient.SendAuthedAsync(HttpMethod.Get,
            $"api/agents/files/{batchId}/{Uri.EscapeDataString(entry.Name).Replace("%2F", "/")}",
            HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();

        var lastReport = DateTime.UtcNow;
        await using var input = await response.Content.ReadAsStreamAsync();
        await using var output = File.Create(dest);

        var buffer = new byte[64 * 1024];
        long received = 0;
        int read;
        while ((read = await input.ReadAsync(buffer)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read));
            received += read;
            if ((DateTime.UtcNow - lastReport).TotalSeconds >= 1)
            {
                lastReport = DateTime.UtcNow;
                await onProgress(received);
            }
        }

        if (received != entry.Size)
            throw new IOException(
                $"размер не сошёлся: {received} вместо {entry.Size}");
    }

    private static async Task VerifyHash(FileEntry entry, string dir)
    {
        await using var stream = File.OpenRead(LocalPath(dir, entry.Name));
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream));
        if (!hash.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("хеш не сошёлся");
    }

    /// <summary>Строит локальный путь из относительного имени манифеста
    /// (разделитель '/'), отсекая попытки выйти за пределы папки «Материалы».</summary>
    private static string LocalPath(string dir, string name)
    {
        var relative = name.Replace('/', Path.DirectorySeparatorChar);
        var path = Path.GetFullPath(Path.Combine(dir, relative));
        var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"небезопасное имя файла: {name}");
        return path;
    }

    private static async Task Report(string batchId, long done, long total, string state)
    {
        try
        {
            using var response = await AgentClient.SendAuthedAsync(HttpMethod.Post,
                "api/agents/files/progress",
                content: JsonContent.Create(new
                {
                    batchId,
                    bytesDone = done,
                    bytesTotal = total,
                    state
                }));
        }
        catch (Exception ex)
        {
            Log.Error("FileSync: не удалось отправить прогресс", ex);
        }
    }

    private static void ShowNotification()
    {
        try
        {
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
                new FilesReceivedWindow().Show());
        }
        catch (Exception ex)
        {
            Log.Error("FileSync: не удалось показать окно уведомления", ex);
        }
    }
}

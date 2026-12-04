using System.IO;
using System.Text;
using System.Text.Json;

namespace SkadiAdmin;

/// <summary>
/// «Теневая корзина»: зеркалирует содержимое $Recycle.Bin в защищённое
/// хранилище (%ProgramData%\SkadiAdmin\RecycleVault). Если ученик очистил
/// корзину в обход правил — копии остаются, учитель может восстановить.
/// Если корзина очищена в режиме учителя (RestrictionsDisabled) — очистка
/// считается легитимной, теневые копии удаляются вместе с файлами.
/// </summary>
public static class RecycleVault
{
    private const string RecycleRoot = @"C:\$Recycle.Bin";

    private static readonly string VaultRoot =
        Path.Combine(ConfigService.DataDir, "RecycleVault");

    private static FileSystemWatcher? _watcher;
    private static bool _syncQueued;

    private class VaultMeta
    {
        public string ItemId { get; set; } = "";
        public string RName { get; set; } = "";   // имя $R-файла в корзине
        public string Sid { get; set; } = "";
        public string FileName { get; set; } = "";
        public string OriginalPath { get; set; } = "";
        public long Size { get; set; }
        public DateTime DeletedAt { get; set; }
    }

    public static void Start()
    {
        try
        {
            if (!IsRuleActive())
            {
                Log.Info("RecycleVault: правило выключено, зеркалирование не запущено.");
                return;
            }

            EnsureVaultRoot();

            _watcher = new FileSystemWatcher(RecycleRoot)
            {
                IncludeSubdirectories = true,
                EnableRaisingEvents = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size
            };
            _watcher.Created += OnCreated;
            _watcher.Deleted += OnDeleted;
            _watcher.Error += (_, e) =>
                Log.Error("RecycleVault: ошибка watcher", e.GetException());

            // Могли пропустить события, пока агент не был запущен.
            Task.Run(() =>
            {
                SweepExisting();
                EnforceQuota();
                EnqueueSync();
            });
            Log.Info("RecycleVault запущен.");
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка запуска RecycleVault", ex);
        }
    }

    public static void Stop()
    {
        if (_watcher != null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    private static bool IsRuleActive() =>
        ConfigService.Config.Rules.Any(r => r.Type == RuleType.RecycleVault && r.Enabled);

    // ---------- Обработка событий корзины ----------

    private static void OnCreated(object sender, FileSystemEventArgs e)
    {
        if (!IsRFile(e.Name)) return;
        var sid = SidOf(e.Name);
        if (sid == null) return;

        Task.Run(() =>
        {
            try
            {
                MirrorFile(e.FullPath, e.Name!, sid);
            }
            catch (Exception ex)
            {
                Log.Error($"RecycleVault: не удалось зеркалировать {e.Name}", ex);
            }
        });
    }

    private static void OnDeleted(object sender, FileSystemEventArgs e)
    {
        if (!IsRFile(e.Name)) return;
        var sid = SidOf(e.Name);
        if (sid == null) return;

        var meta = FindMetaByRName(sid, Path.GetFileName(e.Name!));
        if (meta == null) return;

        if (ConfigService.RestrictionsDisabled)
        {
            // Режим учителя: очистка корзины легитимна — теневая копия тоже уходит.
            DeleteVaultCopy(meta);
            Log.Info($"RecycleVault: режим учителя, копия {meta.FileName} удалена.");
        }
        else
        {
            // Очистка в обход правил: копия остаётся, учителю — событие.
            Log.Info($"RecycleVault: корзина очищена, копия сохранена: {meta.FileName}");
            ReportQueue.Enqueue("recycle_emptied", new
            {
                fileName = meta.FileName,
                originalPath = meta.OriginalPath,
                size = meta.Size
            });
        }
        EnqueueSync();
    }

    /// <summary>Копирует $R-файл в хранилище (с ретраями на случай блокировки).</summary>
    private static void MirrorFile(string fullPath, string relName, string sid)
    {
        var meta = ParseIMetadata(fullPath);
        if (meta == null)
        {
            Log.Info($"RecycleVault: нет метаданных $I для {relName}, пропуск.");
            return;
        }
        meta.Sid = sid;
        meta.RName = Path.GetFileName(relName);
        meta.ItemId = Guid.NewGuid().ToString("N");

        // Уже зеркалируем (повторное событие) — не дублируем.
        if (FindMetaByRName(sid, meta.RName) != null)
            return;

        var maxFile = ConfigService.Config.VaultMaxFileMb * 1024L * 1024L;
        if (meta.Size > maxFile)
        {
            Log.Info($"RecycleVault: файл {meta.FileName} ({meta.Size} байт) больше лимита, пропуск.");
            ReportQueue.Enqueue("vault_skipped", new
            {
                fileName = meta.FileName, meta.Size
            });
            return;
        }

        var dataPath = DataPath(meta);
        Directory.CreateDirectory(Path.GetDirectoryName(dataPath)!);
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                File.Copy(fullPath, dataPath);
                break;
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(300 * attempt);
            }
        }
        File.WriteAllText(MetaPath(meta),
            JsonSerializer.Serialize(meta, JsonOptions));

        EnforceQuota();
        EnqueueSync();
    }

    /// <summary>Дозеркалирование файлов, попавших в корзину, пока агент не работал.</summary>
    private static void SweepExisting()
    {
        foreach (var sidDir in Directory.EnumerateDirectories(RecycleRoot))
        {
            var sid = Path.GetFileName(sidDir);
            foreach (var rFile in Directory.EnumerateFiles(sidDir, "$R*"))
            {
                try
                {
                    var rName = Path.GetFileName(rFile);
                    if (FindMetaByRName(sid, rName) != null)
                        continue; // уже зеркалируется
                    MirrorFile(rFile, Path.Combine(sid, rName), sid);
                }
                catch (Exception ex)
                {
                    Log.Error($"RecycleVault: sweep {rFile}", ex);
                }
            }
        }
    }

    // ---------- Команды учителя (restore / purge) ----------

    /// <summary>Вызывается из AgentClient.PullConfig при наличии секции restore.</summary>
    public static void HandleCommands(JsonElement restore)
    {
        var commands = new List<(string Id, string ItemId, string Action)>();
        foreach (var cmd in restore.EnumerateArray())
        {
            var id = cmd.GetProperty("id").GetString() ?? "";
            var itemId = cmd.GetProperty("itemId").GetString() ?? "";
            var action = cmd.TryGetProperty("action", out var a)
                ? a.GetString() ?? "restore" : "restore";
            if (id.Length > 0 && itemId.Length > 0)
                commands.Add((id, itemId, action));
        }
        if (commands.Count == 0) return;

        Task.Run(() =>
        {
            foreach (var cmd in commands)
            {
                try
                {
                    ExecuteCommand(cmd.Id, cmd.ItemId, cmd.Action);
                }
                catch (Exception ex)
                {
                    Log.Error($"RecycleVault: команда {cmd.Action} {cmd.ItemId}", ex);
                    ReportQueue.Enqueue("restore_error", new
                    {
                        id = cmd.Id, itemId = cmd.ItemId, error = ex.Message
                    });
                }
            }
            EnqueueSync();
        });
    }

    private static void ExecuteCommand(string id, string itemId, string action)
    {
        var meta = FindMetaByItemId(itemId);
        if (meta == null)
        {
            ReportQueue.Enqueue("restore_error", new
                { id, itemId, error = "запись не найдена" });
            return;
        }

        if (action == "purge")
        {
            DeleteVaultCopy(meta);
            Log.Info($"RecycleVault: безвозвратно удалён {meta.FileName}");
            ReportQueue.Enqueue("vault_purged", new { id, itemId });
            return;
        }

        // Восстановление: в исходный путь, либо в «Восстановленные» на рабочем столе.
        var target = meta.OriginalPath;
        if (File.Exists(target) ||
            !Directory.Exists(Path.GetDirectoryName(target) ?? ""))
        {
            target = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "Восстановленные", meta.FileName);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(DataPath(meta), target);
        DeleteVaultCopy(meta);
        Log.Info($"RecycleVault: восстановлен {meta.FileName} → {target}");
        ReportQueue.Enqueue("restored", new { id, itemId, targetPath = target });
    }

    // ---------- Хранилище ----------

    private static void EnsureVaultRoot()
    {
        if (Directory.Exists(VaultRoot))
            return;
        Directory.CreateDirectory(VaultRoot);
        try
        {
            // Только администраторы и SYSTEM: ученик не должен читать/чистить.
            var startInfo = new System.Diagnostics.ProcessStartInfo("icacls", 
                $"\"{VaultRoot}\" /inheritance:r /grant:r " +
                "\"Administrators:(OI)(CI)F\" \"SYSTEM:(OI)(CI)F\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            using var proc = System.Diagnostics.Process.Start(startInfo);
            proc?.WaitForExit(10_000);
        }
        catch (Exception ex)
        {
            Log.Error("RecycleVault: не удалось выставить ACL на хранилище", ex);
        }
    }

    /// <summary>Файлы в корзине: $R… (данные), метаданные — $I… с тем же хвостом.</summary>
    private static bool IsRFile(string? relName)
    {
        if (string.IsNullOrEmpty(relName)) return false;
        var name = Path.GetFileName(relName);
        return name.StartsWith("$R", StringComparison.OrdinalIgnoreCase);
    }

    private static string? SidOf(string? relName)
    {
        if (string.IsNullOrEmpty(relName)) return null;
        // Путь относительно корня: <SID>\$R…
        var parts = relName.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Length >= 2 ? parts[0] : null;
    }

    /// <summary>Парсит $I-метаданные (Windows 7+): размер, время удаления, исходный путь.</summary>
    private static VaultMeta? ParseIMetadata(string rFullPath)
    {
        var iPath = Path.Combine(
            Path.GetDirectoryName(rFullPath)!,
            "$I" + Path.GetFileName(rFullPath)[2..]);
        if (!File.Exists(iPath))
            return null;

        var bytes = File.ReadAllBytes(iPath);
        if (bytes.Length < 24) return null;

        var version = BitConverter.ToInt64(bytes, 0);
        var size = BitConverter.ToInt64(bytes, 8);
        var deletedAt = DateTime.FromFileTimeUtc(BitConverter.ToInt64(bytes, 16)).ToLocalTime();

        string original;
        if (version >= 2 && bytes.Length >= 28)
        {
            var chars = BitConverter.ToInt32(bytes, 24);
            var len = Math.Min(chars * 2, bytes.Length - 28);
            original = Encoding.Unicode.GetString(bytes, 28, len).TrimEnd('\0');
        }
        else if (bytes.Length >= 24 + 520)
        {
            original = Encoding.Unicode.GetString(bytes, 24, 520).TrimEnd('\0');
        }
        else
        {
            return null;
        }

        return new VaultMeta
        {
            FileName = Path.GetFileName(original),
            OriginalPath = original,
            Size = size,
            DeletedAt = deletedAt
        };
    }

    private static string DataPath(VaultMeta meta) =>
        Path.Combine(VaultRoot, meta.Sid, meta.ItemId + ".data");

    private static string MetaPath(VaultMeta meta) =>
        Path.Combine(VaultRoot, meta.Sid, meta.ItemId + ".meta.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private static List<VaultMeta> LoadAll()
    {
        var result = new List<VaultMeta>();
        if (!Directory.Exists(VaultRoot)) return result;

        foreach (var metaFile in Directory.EnumerateFiles(
                     VaultRoot, "*.meta.json", SearchOption.AllDirectories))
        {
            try
            {
                var meta = JsonSerializer.Deserialize<VaultMeta>(
                    File.ReadAllText(metaFile), JsonOptions);
                if (meta != null && File.Exists(DataPath(meta)))
                    result.Add(meta);
            }
            catch
            {
                // Битая запись — удаляем пару файлов.
                try
                {
                    var itemId = Path.GetFileName(metaFile).Replace(".meta.json", "");
                    var dir = Path.GetDirectoryName(metaFile)!;
                    File.Delete(metaFile);
                    File.Delete(Path.Combine(dir, itemId + ".data"));
                }
                catch { /* не критично */ }
            }
        }
        return result;
    }

    private static VaultMeta? FindMetaByRName(string sid, string rName) =>
        LoadAll().FirstOrDefault(m => m.Sid == sid &&
            m.RName.Equals(rName, StringComparison.OrdinalIgnoreCase));

    private static VaultMeta? FindMetaByItemId(string itemId) =>
        LoadAll().FirstOrDefault(m => m.ItemId == itemId);

    private static void DeleteVaultCopy(VaultMeta meta)
    {
        try { File.Delete(DataPath(meta)); } catch { /* уже удалён */ }
        try { File.Delete(MetaPath(meta)); } catch { }
    }

    /// <summary>Вытеснение старейших записей при превышении квоты.</summary>
    private static void EnforceQuota()
    {
        var quota = ConfigService.Config.VaultQuotaMb * 1024L * 1024L;
        var items = LoadAll();
        long total = items.Sum(i => i.Size);
        if (total <= quota) return;

        foreach (var item in items.OrderBy(i => i.DeletedAt))
        {
            if (total <= quota) break;
            total -= item.Size;
            DeleteVaultCopy(item);
            Log.Info($"RecycleVault: квота, вытеснена запись {item.FileName}.");
        }
    }

    // ---------- Отчётность ----------

    /// <summary>Полный снапшот хранилища — сервер upsert'ит по itemId.</summary>
    private static void EnqueueSync()
    {
        if (_syncQueued) return; // не раздуваем очередь при лавине событий
        _syncQueued = true;
        try
        {
            var items = LoadAll().Select(m => new
            {
                itemId = m.ItemId,
                fileName = m.FileName,
                originalPath = m.OriginalPath,
                size = m.Size,
                deletedAt = m.DeletedAt.ToUniversalTime().ToString("O")
            }).ToList();
            ReportQueue.Enqueue("vault_sync", new { items });
        }
        finally
        {
            _syncQueued = false;
        }
    }
}

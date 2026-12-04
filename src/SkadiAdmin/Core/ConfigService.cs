using System.IO;
using System.Text.Json;

namespace SkadiAdmin;

public class AppConfig
{
    public string MasterPassword { get; set; } = "admin";
    public string SeniorPassword { get; set; } = "senior";
    public bool AllRestrictionsDisabled { get; set; }
    public int ConfigVersion { get; set; } = 1;
    public NetworkRulesConfig NetworkRules { get; set; } = new();

    /// <summary>Адрес учительского сервера, напр. http://192.168.1.10:5123. Пусто = локальный режим.</summary>
    public string ServerUrl { get; set; } = "";

    /// <summary>Общий секрет кабинета для discovery.</summary>
    public string DiscoverySecret { get; set; } = "skadi-classroom";

    /// <summary>Серверная версия профиля, применённая сейчас.</summary>
    public int ProfileVersion { get; set; }

    /// <summary>Id применённого серверного профиля; null — персональные правила или локальный режим.</summary>
    public int? ProfileId { get; set; }

    /// <summary>Серверная временная разблокировка (UTC).</summary>
    public DateTime? UnlockUntil { get; set; }

    /// <summary>Источник правил: local | server | cache.</summary>
    public string Source { get; set; } = "local";

    /// <summary>Понятное учителю имя компьютера; по умолчанию — ID машины.</summary>
    public string DisplayName { get; set; } = "";

    public List<Rule> Rules { get; set; } = new();

    /// <summary>Теневая корзина: лимит зеркалируемого файла, МБ.</summary>
    public int VaultMaxFileMb { get; set; } = 200;

    /// <summary>Теневая корзина: общий потолок хранилища, МБ.</summary>
    public int VaultQuotaMb { get; set; } = 2048;
}

public class NetworkRulesConfig
{
    public string BlockRule { get; set; } = "Skadi_Block_External";
    public string AllowRule { get; set; } = "Skadi_Allow_Local";
    public string LocalSubnet { get; set; } = "";
    public string? ServerIp { get; set; }

    /// <summary>true, когда установщик создал правила брандмауэра.</summary>
    public bool Enabled { get; set; }
}

public class Rule
{
    public string Name { get; set; } = "";
    public RuleType Type { get; set; }
    public string Target { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public enum RuleType
{
    ExeName,
    Extension,
    Wifi,
    ExplorerFileOps,
    Wallpaper,
    ControlPanel,
    PermanentDelete,
    RecycleVault
}

public static class ConfigService
{
    public static readonly string DataDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SkadiAdmin");

    private static readonly string ConfigPath = Path.Combine(DataDir, "config.json");
    private static readonly string CachePath = Path.Combine(DataDir, "config.cache.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public static AppConfig Config { get; private set; } = new();

    /// <summary>Рантайм-перекрытие: пока вставлена флешка учителя, ограничения выключены (в конфиг не пишется).</summary>
    public static bool UsbOverrideActive;

    /// <summary>Итоговое состояние ограничений с учётом кнопки, флешки и серверной разблокировки.</summary>
    public static bool RestrictionsDisabled =>
        Config.AllRestrictionsDisabled || UsbOverrideActive ||
        (Config.UnlockUntil.HasValue && Config.UnlockUntil.Value > DateTime.UtcNow);

    public static void Load()
    {
        if (File.Exists(ConfigPath))
        {
            try
            {
                Config = JsonSerializer.Deserialize<AppConfig>(
                    File.ReadAllText(ConfigPath), JsonOptions) ?? new AppConfig();
                // Секция могла отсутствовать в старых конфигах.
                Config.NetworkRules ??= new NetworkRulesConfig();
                ApplyDisplayName();
                MergeDefaultRules();
                ApplyCacheIfNeeded();
                return;
            }
            catch
            {
                // Битый конфиг — пересоздаём дефолтный.
            }
        }

        Config = CreateDefault();
        ApplyDisplayName();
        Save();
    }

    public static void Save()
    {
        Directory.CreateDirectory(DataDir);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Config, JsonOptions));
    }

    /// <summary>Кеш серверного конфига для работы при недоступном сервере.</summary>
    public static void SaveCache(int? profileId, int version, List<Rule> rules)
    {
        Directory.CreateDirectory(DataDir);
        var cache = new { profileId, version, rules };
        File.WriteAllText(CachePath, JsonSerializer.Serialize(cache, JsonOptions));
    }

    /// <summary>Если правила пришли с сервера, а сервер недоступен — работаем на кеше.</summary>
    private static void ApplyCacheIfNeeded()
    {
        if (Config.Source == "local" || !File.Exists(CachePath))
            return;

        try
        {
            var cache = JsonDocument.Parse(File.ReadAllText(CachePath)).RootElement;
            int cacheVersion = cache.GetProperty("version").GetInt32();
            int? cacheProfileId = cache.TryGetProperty("profileId", out var pid) &&
                pid.ValueKind == JsonValueKind.Number ? pid.GetInt32() : null;
            var rules = cache.GetProperty("rules")
                .Deserialize<List<Rule>>(JsonOptions) ?? new List<Rule>();

            Config.Rules = rules;
            Config.ProfileVersion = cacheVersion;
            Config.ProfileId = cacheProfileId;
            Config.Source = "cache";
            Log.Info($"Серверный конфиг применён из кеша (v{cacheVersion}).");
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка чтения кеша конфига", ex);
        }
    }

    /// <summary>
    /// Дополняет существующий локальный конфиг дефолтными правилами, которых
    /// в нём нет (появились в новых версиях агента). Только для локального
    /// источника правил — серверный конфиг приходит целиком.
    /// </summary>
    private static void MergeDefaultRules()
    {
        if (Config.Source != "local")
            return;

        var names = new HashSet<string>(Config.Rules.Select(r => r.Name));
        var missing = CreateDefault().Rules.Where(r => !names.Contains(r.Name)).ToList();
        if (missing.Count == 0)
            return;

        Config.Rules.AddRange(missing);
        Save();
        Log.Info($"Добавлены новые дефолтные правила: {missing.Count} шт.");
    }

    /// <summary>Инкремент версии конфига при изменениях из UI.</summary>
    public static void BumpVersion() => Config.ConfigVersion++;

    /// <summary>
    /// Имя компьютера для учителя: из displayname.txt (пишет установщик),
    /// иначе — ID машины.
    /// </summary>
    private static void ApplyDisplayName()
    {
        if (!string.IsNullOrWhiteSpace(Config.DisplayName))
            return;

        var path = Path.Combine(DataDir, "displayname.txt");
        try
        {
            if (File.Exists(path))
                Config.DisplayName = File.ReadAllText(path).Trim();
        }
        catch
        {
            // Не смогли прочитать — возьмём ID машины.
        }
        if (string.IsNullOrWhiteSpace(Config.DisplayName))
            Config.DisplayName = AgentClient.MachineId;
    }

    private static AppConfig CreateDefault() => new()
    {
        Rules =
        {
            new Rule { Name = "Ограничение интернета (локальная сеть доступна)",
                Type = RuleType.Wifi },
            new Rule { Name = "Запрет установщиков (.msi)", Type = RuleType.Extension, Target = ".msi" },
            new Rule { Name = "Запрет удаления/перемещения файлов в Проводнике",
                Type = RuleType.ExplorerFileOps },
            new Rule { Name = "Запрет смены фона рабочего стола",
                Type = RuleType.Wallpaper },
            new Rule { Name = "Запрет открытия Панели управления",
                Type = RuleType.ControlPanel },
            new Rule { Name = "Запрет полного удаления файлов (Shift+Delete)",
                Type = RuleType.PermanentDelete },
            new Rule { Name = "Сохранять удалённые файлы для учителя",
                Type = RuleType.RecycleVault },
            new Rule
            {
                Name = "Запрет Roblox",
                Type = RuleType.ExeName,
                Target = "RobloxInstaller.exe;RobloxPlayer.exe;RobloxPlayerBeta.exe;" +
                         "RobloxPlayerLauncher.exe;RobloxStudio.exe;RobloxStudioLauncherBeta.exe;" +
                         "Roblox.exe;RobloxApp.exe;RobloxStudioBeta.exe"
            },
            new Rule
            {
                Name = "Запрет Minecraft / TLauncher",
                Type = RuleType.ExeName,
                Target = "TLauncher.exe;Minecraft.exe;MinecraftLauncher.exe"
            },
            new Rule
            {
                Name = "Запрет World of Tanks",
                Type = RuleType.ExeName,
                Target = "WorldOfTanks.exe"
            },
            new Rule
            {
                Name = "Запрет War Thunder",
                Type = RuleType.ExeName,
                Target = "aces.exe;aces_BE.exe;aces-min-cpu.exe;launcher.exe;" +
                         "wt_launcher.exe;eac_wt_mlauncher.exe"
            }
        }
    };
}

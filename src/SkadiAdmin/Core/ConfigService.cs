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
    public List<Rule> Rules { get; set; } = new();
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
    Wallpaper
}

public static class ConfigService
{
    public static readonly string DataDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SkadiAdmin");

    private static readonly string ConfigPath = Path.Combine(DataDir, "config.json");

    public static AppConfig Config { get; private set; } = new();

    /// <summary>Рантайм-перекрытие: пока вставлена флешка учителя, ограничения выключены (в конфиг не пишется).</summary>
    public static bool UsbOverrideActive;

    /// <summary>Итоговое состояние ограничений с учётом кнопки и флешки.</summary>
    public static bool RestrictionsDisabled =>
        Config.AllRestrictionsDisabled || UsbOverrideActive;

    public static void Load()
    {
        if (File.Exists(ConfigPath))
        {
            try
            {
                Config = JsonSerializer.Deserialize<AppConfig>(
                    File.ReadAllText(ConfigPath)) ?? new AppConfig();
                // Секция могла отсутствовать в старых конфигах.
                Config.NetworkRules ??= new NetworkRulesConfig();
                return;
            }
            catch
            {
                // Битый конфиг — пересоздаём дефолтный.
            }
        }

        Config = CreateDefault();
        Save();
    }

    public static void Save()
    {
        Directory.CreateDirectory(DataDir);
        var json = JsonSerializer.Serialize(Config,
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(ConfigPath, json);
    }

    /// <summary>Инкремент версии конфига при изменениях из UI.</summary>
    public static void BumpVersion() => Config.ConfigVersion++;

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

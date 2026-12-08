using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Win32;

namespace SkadiAdmin;

/// <summary>
/// Клиент учительского сервера: регистрация, вытягивание конфига (раз в ~7 с),
/// heartbeat + батч событий (раз в 30 с). Управление только исходящими
/// запросами с токеном машины (DPAPI в agent.token).
/// </summary>
public static class AgentClient
{
    /// <summary>Версия агента — из сборки (csproj Version).</summary>
    public static readonly string AgentVersion =
        (System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)
        ?.InformationalVersion.Split('+')[0] ?? "0.0.0";
    private static readonly TimeSpan ConfigInterval = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(30);

    private static readonly string TokenPath =
        Path.Combine(ConfigService.DataDir, "agent.token");

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    private static DispatcherTimer? _configTimer;
    private static DispatcherTimer? _heartbeatTimer;
    private static string? _token;
    private static string? _restartReason = "startup";
    private static bool _registered;

    public static string MachineId { get; } = GetMachineId();

    /// <summary>Серверный конфиг применён — UI может обновить список правил.</summary>
    public static event Action? ConfigApplied;

    public static void Start()
    {
        var cfg = ConfigService.Config;
        if (string.IsNullOrWhiteSpace(cfg.ServerUrl))
        {
            Log.Info("AgentClient: сервер не задан, локальный режим. " +
                     "Жду probe от учительского клиента.");
            return;
        }

        Http.BaseAddress = new Uri(cfg.ServerUrl.TrimEnd('/') + "/");
        LoadToken();

        _configTimer = new DispatcherTimer { Interval = ConfigInterval };
        _configTimer.Tick += async (_, _) => await Safe(PullConfig);
        _configTimer.Start();

        _heartbeatTimer = new DispatcherTimer { Interval = HeartbeatInterval };
        _heartbeatTimer.Tick += async (_, _) => await Safe(Heartbeat);
        _heartbeatTimer.Start();

        _ = Safe(PullConfig);
        Log.Info($"AgentClient запущен (сервер {cfg.ServerUrl}, machine {MachineId}).");
    }

    private static async Task Safe(Func<Task> action)
    {
        try { await action(); }
        // Учитель выключен или сеть упала — штатная ситуация, без стектрейса.
        catch (HttpRequestException ex)
        {
            Log.Info($"AgentClient: сервер недоступен ({ex.Message})");
        }
        catch (TaskCanceledException)
        {
            Log.Info("AgentClient: таймаут запроса к серверу.");
        }
        catch (Exception ex) { Log.Error("AgentClient", ex); }
    }

    /// <summary>Переподключение к новому серверу (после «кто первый постучался»).</summary>
    public static void Restart()
    {
        _configTimer?.Stop();
        _heartbeatTimer?.Stop();
        _configTimer = null;
        _heartbeatTimer = null;
        _token = null;
        _registered = false;
        Start();
    }

    private static string GetMachineId()
    {
        try
        {
            return Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography",
                "MachineGuid", "")?.ToString() ?? Environment.MachineName;
        }
        catch
        {
            return Environment.MachineName;
        }
    }

    // ---------- Токен (DPAPI) ----------

    private static void LoadToken()
    {
        try
        {
            if (!File.Exists(TokenPath)) return;
            var bytes = ProtectedData.Unprotect(
                Convert.FromBase64String(File.ReadAllText(TokenPath)),
                null, DataProtectionScope.LocalMachine);
            _token = Encoding.UTF8.GetString(bytes);
            _registered = true;
        }
        catch (Exception ex)
        {
            Log.Error("AgentClient: не удалось прочитать токен, перерегистрация", ex);
            _token = null;
        }
    }

    private static void SaveToken(string token)
    {
        var bytes = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(token), null, DataProtectionScope.LocalMachine);
        Directory.CreateDirectory(ConfigService.DataDir);
        File.WriteAllText(TokenPath, Convert.ToBase64String(bytes));
    }

    // ---------- API ----------

    /// <summary>Запрос к серверу с токеном машины (для FileSync и др.).</summary>
    internal static async Task<HttpResponseMessage> SendAuthedAsync(
        HttpMethod method, string url,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead,
        HttpContent? content = null)
    {
        if (!_registered)
            throw new InvalidOperationException("агент не зарегистрирован на сервере");

        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new("Bearer", _token);
        return await Http.SendAsync(request, completion);
    }

    private static async Task Register()
    {
        var response = await Http.PostAsJsonAsync("api/agents/register", new
        {
            machineId = MachineId,
            hostname = Environment.MachineName,
            displayName = ConfigService.Config.DisplayName,
            version = AgentVersion
        });
        response.EnsureSuccessStatusCode();

        var doc = await response.Content.ReadFromJsonAsync<JsonElement>();
        _token = doc.GetProperty("token").GetString();
        if (_token != null)
        {
            SaveToken(_token);
            _registered = true;
            Log.Info("AgentClient: зарегистрирован на сервере.");
        }
    }

    private static async Task PullConfig()
    {
        if (!_registered)
        {
            await Register();
            if (!_registered) return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/agents/config");
        request.Headers.Authorization = new("Bearer", _token);
        var response = await Http.SendAsync(request);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            _registered = false; // токен протух — перерегистрируемся на следующем цикле
            return;
        }
        response.EnsureSuccessStatusCode();

        var doc = await response.Content.ReadFromJsonAsync<JsonElement>();
        var cfg = ConfigService.Config;

        // Серверная разблокировка с TTL.
        if (doc.TryGetProperty("override", out var ov) &&
            ov.ValueKind == JsonValueKind.Object &&
            ov.TryGetProperty("until", out var until))
        {
            cfg.UnlockUntil = until.GetDateTime();
        }
        else
        {
            cfg.UnlockUntil = null;
        }

        // Партия файлов от учителя (если есть) — скачиваем в фоне.
        if (doc.TryGetProperty("files", out var filesEl) &&
            filesEl.ValueKind == JsonValueKind.Object)
        {
            FileSync.HandlePending(filesEl);
        }

        // Команды восстановления из теневой корзины.
        if (doc.TryGetProperty("restore", out var restoreEl) &&
            restoreEl.ValueKind == JsonValueKind.Array)
        {
            RecycleVault.HandleCommands(restoreEl);
        }

        // Правила обновляем при смене профиля или расхождении версий
        // (у разных профилей версии могут совпадать).
        int version = doc.GetProperty("version").GetInt32();
        int? profileId = doc.TryGetProperty("profileId", out var pidEl) &&
            pidEl.ValueKind == JsonValueKind.Number ? pidEl.GetInt32() : null;
        if ((version != cfg.ProfileVersion || profileId != cfg.ProfileId) &&
            doc.TryGetProperty("rules", out var rules))
        {
            var parsed = rules.Deserialize<List<Rule>>(new JsonSerializerOptions
            {
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
                PropertyNameCaseInsensitive = true
            }) ?? new List<Rule>();

            cfg.Rules = parsed;
            cfg.ProfileVersion = version;
            cfg.ProfileId = profileId;
            cfg.Source = "server";
            ConfigService.SaveCache(profileId, version, parsed);
            ConfigService.Save();

            Log.Info($"AgentClient: применён серверный конфиг " +
                     $"(профиль {profileId?.ToString() ?? "персональный"}, v{version}, " +
                     $"{parsed.Count} правил).");

            ConfigApplied?.Invoke();

            // Правила изменились — переприменяем активные стражи.
            WallpaperGuard.Apply();
            NetworkGuard.Check();
        }
    }

    private static async Task Heartbeat()
    {
        if (!_registered) return;

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/agents/heartbeat")
        {
            Content = JsonContent.Create(new
            {
                machineId = MachineId,
                currentVersion = ConfigService.Config.ProfileVersion,
                displayName = ConfigService.Config.DisplayName,
                restartReason = _restartReason
            })
        };
        request.Headers.Authorization = new("Bearer", _token);
        var response = await Http.SendAsync(request);
        if (response.IsSuccessStatusCode)
            _restartReason = null;

        await FlushReports();
    }

    private static async Task FlushReports()
    {
        var events = ReportQueue.Drain();
        if (events.Count == 0) return;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/agents/report")
            {
                Content = JsonContent.Create(new { machineId = MachineId, events })
            };
            request.Headers.Authorization = new("Bearer", _token);
            var response = await Http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                ReportQueue.Restore(events);
        }
        catch
        {
            ReportQueue.Restore(events); // offline — вернём в очередь
        }
    }
}

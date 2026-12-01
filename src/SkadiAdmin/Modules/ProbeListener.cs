using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace SkadiAdmin;

/// <summary>
/// Листенер обнаружения (TCP 5123): учительский клиент сканирует подсеть
/// и шлёт "SKADI-PROBE &lt;секрет&gt;". Агент с верным секретом отвечает
/// {machineId, hostname, version, configVersion}. Если сервер ещё не задан —
/// запоминает стучащегося как учительский («кто первый постучался — тот и админ»).
/// </summary>
public static class ProbeListener
{
    public const int Port = 5123;
    private const string ProbePrefix = "SKADI-PROBE ";
    private const string AgentVersion = "0.0.2";

    private static CancellationTokenSource? _cts;

    public static void Start()
    {
        _cts = new CancellationTokenSource();
        Task.Run(() => Listen(_cts.Token));
        Log.Info($"ProbeListener запущен (TCP {Port}).");
    }

    public static void Stop() => _cts?.Cancel();

    private static async Task Listen(CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Any, Port);
        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            Log.Error($"ProbeListener: порт {Port} недоступен", ex);
            return;
        }

        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Error("ProbeListener", ex);
                continue;
            }
            _ = Handle(client);
        }

        listener.Stop();
    }

    private static async Task Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 3000;
                client.SendTimeout = 3000;
                var remote = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
                if (!DiscoveryListener.IsLocalSubnet(remote)) return;

                var stream = client.GetStream();
                var buffer = new byte[512];
                var read = await stream.ReadAsync(buffer);
                var line = Encoding.UTF8.GetString(buffer, 0, read).Trim();

                if (!line.StartsWith(ProbePrefix) ||
                    line[ProbePrefix.Length..] != ConfigService.Config.DiscoverySecret)
                    return; // чужой запрос — молчим

                AdoptServer(remote);

                var reply = JsonSerializer.Serialize(new
                {
                    machineId = AgentClient.MachineId,
                    hostname = Environment.MachineName,
                    version = AgentVersion,
                    configVersion = ConfigService.Config.ProfileVersion
                });
                await stream.WriteAsync(Encoding.UTF8.GetBytes(reply));
            }
            catch
            {
                // Обрыв соединения любопытным сканером — не ошибка.
            }
        }
    }

    /// <summary>В сети всегда один учительский клиент: стучащий с верным
    /// секретом и становится сервером. Повторный probe от другого ноутбука
    /// переназначает сервер; кешированный конфиг при этом сохраняется.</summary>
    private static void AdoptServer(IPAddress teacherIp)
    {
        var serverUrl = $"http://{teacherIp}:{Port}";
        if (ConfigService.Config.ServerUrl == serverUrl)
            return;

        var previous = ConfigService.Config.ServerUrl;
        ConfigService.Config.ServerUrl = serverUrl;
        ConfigService.Save();
        Log.Info($"ProbeListener: сервер {serverUrl}" +
                 (string.IsNullOrWhiteSpace(previous) ? " принят." : $" заменил {previous}."));

        System.Windows.Application.Current?.Dispatcher.Invoke(AgentClient.Restart);
    }
}

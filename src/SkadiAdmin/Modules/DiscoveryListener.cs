using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace SkadiAdmin;

/// <summary>
/// UDP-listener для обнаружения агента учительским клиентом.
/// Отвечает только в подсети кабинета и только на запрос с верным секретом.
/// Никаких команд не выполняет — отдаёт {machineId, hostname, version}.
/// </summary>
public static class DiscoveryListener
{
    public const int Port = 5124;
    private const string Probe = "SKADI_DISCOVER:";
    private const string AgentVersion = "0.0.2";

    private static readonly TimeSpan RateLimit = TimeSpan.FromSeconds(1);
    private static readonly Dictionary<string, DateTime> _lastReply = new();

    private static CancellationTokenSource? _cts;

    public static void Start()
    {
        _cts = new CancellationTokenSource();
        Task.Run(() => Listen(_cts.Token));
        Log.Info($"DiscoveryListener запущен (UDP {Port}).");
    }

    public static void Stop() => _cts?.Cancel();

    private static async Task Listen(CancellationToken ct)
    {
        using var udp = new UdpClient(Port);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveAsync(ct);
                var message = Encoding.UTF8.GetString(result.Buffer);
                var secret = ConfigService.Config.DiscoverySecret;

                if (!message.StartsWith(Probe) ||
                    message[Probe.Length..] != secret)
                    continue; // чужой или некорректный запрос — молчим

                var fromIp = result.RemoteEndPoint.Address;
                if (!IsLocalSubnet(fromIp) || IsRateLimited(fromIp))
                    continue;

                var reply = JsonSerializer.Serialize(new
                {
                    machineId = AgentClient.MachineId,
                    hostname = Environment.MachineName,
                    version = AgentVersion
                });
                var bytes = Encoding.UTF8.GetBytes(reply);
                await udp.SendAsync(bytes, result.RemoteEndPoint, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Error("DiscoveryListener", ex);
                await Task.Delay(1000, ct);
            }
        }
    }

    /// <summary>Отправитель в одной из локальных подсетей машины?</summary>
    private static bool IsLocalSubnet(IPAddress remote)
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;

                foreach (var addr in nic.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork ||
                        addr.IPv4Mask is null)
                        continue;

                    var ip = addr.Address.GetAddressBytes();
                    var mask = addr.IPv4Mask.GetAddressBytes();
                    var rem = remote.GetAddressBytes();
                    if (rem.Length != 4) continue;

                    bool same = true;
                    for (int i = 0; i < 4; i++)
                        if ((ip[i] & mask[i]) != (rem[i] & mask[i])) { same = false; break;

                    }
                    if (same) return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static bool IsRateLimited(IPAddress ip)
    {
        var key = ip.ToString();
        var now = DateTime.UtcNow;
        if (_lastReply.TryGetValue(key, out var last) && now - last < RateLimit)
            return true;
        _lastReply[key] = now;
        return false;
    }
}

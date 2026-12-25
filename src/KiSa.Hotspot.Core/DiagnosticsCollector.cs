using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KiSa.Hotspot.Core;

public sealed class DiagnosticsCollector
{
    private readonly IHotspotManager _hotspot;
    private readonly IUpstreamResolver _resolver;
    private readonly IDriverChecker _driverChecker;
    private readonly INatManager _nat;
    private readonly string? _logsDirectory;

    public DiagnosticsCollector(
        IHotspotManager hotspot,
        IUpstreamResolver resolver,
        IDriverChecker driverChecker,
        INatManager nat,
        string? logsDirectory = null)
    {
        _hotspot = hotspot;
        _resolver = resolver;
        _driverChecker = driverChecker;
        _nat = nat;
        _logsDirectory = logsDirectory;
    }

    public async Task<string> CollectAsync(
        AppSettings settings,
        EngineStatus engineStatus,
        CancellationToken cancellationToken = default,
        UpstreamInfo? upstreamInfo = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(engineStatus);

        var hotspot = _hotspot.GetStatus();
        var clients = _hotspot.GetClients();
        var driver = _driverChecker.Check();
        var upstream = upstreamInfo ?? await _resolver.ResolveAsync(settings.ManualUpstreamIp, cancellationToken).ConfigureAwait(false);
        var localProbeResult = await ProbeLocalAsync(settings.LocalProbeAddress, cancellationToken).ConfigureAwait(false);
        var counters = _nat.GetCounters();
        var adapters = GetAdaptersSummary();

        var text = new StringBuilder();
        text.AppendLine("KiSa Hotspot — диагностика");
        text.AppendLine("Дата: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        text.AppendLine("ОС: " + Environment.OSVersion.VersionString);
        text.AppendLine("Настройки: ManualUpstreamIp=" + (settings.ManualUpstreamIp ?? "авто")
            + ", LocalProbeAddress=" + (settings.LocalProbeAddress ?? "-")
            + ", StartWithWindows=" + settings.StartWithWindows
            + ", StartupMode=" + settings.StartupMode);
        text.AppendLine();
        text.AppendLine("Движок: " + engineStatus.State + " — " + engineStatus.Message);
        text.AppendLine("  selected=" + (engineStatus.UpstreamIp ?? "-")
            + ", ssid=" + (engineStatus.HotspotSsid ?? "-")
            + ", clients=" + engineStatus.Clients
            + ", outRewritten=" + engineStatus.OutRewritten
            + ", inRewritten=" + engineStatus.InRewritten);
        text.AppendLine("NAT: frames=" + counters.Frames
            + ", outRewritten=" + counters.OutRewritten
            + ", inRewritten=" + counters.InRewritten
            + ", activeMappings=" + counters.ActiveMappings
            + ", sendErrors=" + counters.SendErrors
            + ", fragmentsSkipped=" + counters.FragmentsSkipped);
        text.AppendLine();
        text.AppendLine("Хотспот: " + (hotspot.Available ? "доступен" : "недоступен")
            + ", on=" + hotspot.IsOn
            + ", ssid=" + (hotspot.Ssid ?? "-")
            + ", band=" + (hotspot.Band ?? "-")
            + ", clients=" + hotspot.ClientCount + "/" + hotspot.MaxClientCount
            + " — " + hotspot.Message);
        text.AppendLine("Клиенты (" + clients.Count + "):");
        foreach (var client in clients)
        {
            var names = client.HostNames.Count == 0 ? "-" : string.Join(", ", client.HostNames);
            text.AppendLine("  " + client.MacAddress + " (" + names + ")");
        }

        text.AppendLine();
        var needWinpkFilter = WinpkFilterRequirement.IsCorrectionNeeded(upstream);
        text.AppendLine("Драйвер WinpkFilter: installed=" + driver.Installed
            + ", running=" + driver.Running
            + ", required=" + needWinpkFilter
            + " — " + driver.Message);
        text.AppendLine("WinpkFilter URL: " + WinpkFilterInfo.ProductUrl + " ; лицензия: " + WinpkFilterInfo.LicensingUrl);
        text.AppendLine("Апстрим: ifIndex=" + upstream.InterfaceIndex
            + ", if=" + upstream.InterfaceName
            + ", selected=" + (upstream.SelectedIp ?? "-")
            + ", vpn=" + upstream.VpnSuspected);
        foreach (var candidate in upstream.Candidates)
        {
            text.AppendLine("  кандидат " + candidate.IpAddress + " tcpOk=" + candidate.TcpProbeOk + " private=" + candidate.IsPrivate);
        }

        if (!string.IsNullOrWhiteSpace(upstream.Warning))
        {
            text.AppendLine("Предупреждение: " + upstream.Warning);
        }

        if (localProbeResult is not null)
        {
            text.AppendLine("Локальная проверка: " + localProbeResult);
        }

        text.AppendLine();
        text.AppendLine("Сетевые адаптеры (IPv4):");
        text.Append(adapters);
        return text.ToString();
    }

    public string SaveReport(string report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var directory = _logsDirectory ?? AppPaths.LogsDirectory;
        System.IO.Directory.CreateDirectory(directory);
        var path = System.IO.Path.Combine(directory, $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        System.IO.File.WriteAllText(path, report, new UTF8Encoding(false));
        return path;
    }

    private static async Task<string?> ProbeLocalAsync(string? address, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        if (!IPAddress.TryParse(address.Trim(), out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return $"локальный адрес {address} — некорректный IPv4-адрес.";
        }

        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(ip, 1000).ConfigureAwait(false);
            return reply.Status == IPStatus.Success
                ? $"локальный адрес {ip} доступен (RTT {reply.RoundtripTime} мс)."
                : $"локальный адрес {ip} недоступен ({reply.Status}).";
        }
        catch (Exception ex)
        {
            return $"локальный адрес {ip} — ошибка проверки: {ex.Message}.";
        }
    }

    private static string GetAdaptersSummary()
    {
        var text = new StringBuilder();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase))
            {
                var properties = nic.GetIPProperties();
                var addresses = properties.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => a.Address.ToString())
                    .ToArray();
                if (addresses.Length == 0)
                {
                    continue;
                }

                var gateways = properties.GatewayAddresses
                    .Select(g => g.Address)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))
                    .Select(a => a.ToString())
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                text.AppendLine("  " + nic.Name + " (" + nic.NetworkInterfaceType + ", " + nic.OperationalStatus + "): "
                    + string.Join(", ", addresses)
                    + (gateways.Length > 0 ? " gw=" + string.Join(", ", gateways) : string.Empty));
            }
        }
        catch (Exception ex)
        {
            text.AppendLine("  ошибка перечисления адаптеров: " + ex.Message);
        }

        return text.ToString();
    }
}

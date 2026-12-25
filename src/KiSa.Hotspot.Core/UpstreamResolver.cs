using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace KiSa.Hotspot.Core;

public sealed class UpstreamResolver : IUpstreamResolver
{
    private static readonly string[] VpnKeywords =
    {
        "vpn", "tap", "tun", "wireguard", "amnezia", "openvpn", "mullvad", "outline", "wintun", "tailscale", "zerotier",
    };

    private readonly IPAddress _probeAddress;
    private readonly int _probePort;
    private readonly TimeSpan _probeTimeout;

    public UpstreamResolver(string probeAddress = "1.1.1.1", int probePort = 443, int timeoutMs = 1500)
    {
        _probeAddress = IPAddress.Parse(probeAddress);
        _probePort = probePort;
        _probeTimeout = TimeSpan.FromMilliseconds(timeoutMs);
    }

    public Task<UpstreamInfo> ResolveAsync(CancellationToken cancellationToken = default)
        => ResolveAsync(null, cancellationToken);

    public async Task<UpstreamInfo> ResolveAsync(string? preferredIp, CancellationToken cancellationToken = default)
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .ToList();

        var vpnInterfaces = interfaces
            .Where(n => IsVpnLike(n) && HasIPv4Gateway(n))
            .Select(n => n.Name)
            .ToList();
        var vpnSuspected = vpnInterfaces.Count > 0;

        var groups = new List<(NetworkInterface Nic, int Index, List<IPAddress> Addresses)>();
        foreach (var nic in interfaces)
        {
            if (!HasIPv4Gateway(nic))
            {
                continue;
            }

            var addresses = nic.GetIPProperties().UnicastAddresses
                .Select(u => u.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Where(a => !IPAddress.IsLoopback(a))
                .Where(a => !IsApipa(a))
                .ToList();
            if (addresses.Count == 0)
            {
                continue;
            }

            var index = nic.GetIPProperties().GetIPv4Properties()?.Index ?? -1;
            groups.Add((nic, index, addresses));
        }

        // Prefer physical/non-VPN interfaces with a gateway; keep VPN interfaces as a fallback for diagnostics.
        var orderedGroups = groups
            .OrderBy(g => vpnInterfaces.Contains(g.Nic.Name) ? 1 : 0)
            .ToList();

        UpstreamInfo? fallback = null;
        foreach (var (nic, index, addresses) in orderedGroups)
        {
            var probeTasks = addresses.Select(a => ProbeAsync(a, cancellationToken)).ToArray();
            var probeResults = await Task.WhenAll(probeTasks).ConfigureAwait(false);
            var candidates = new List<UpstreamCandidate>(addresses.Count);
            for (var i = 0; i < addresses.Count; i++)
            {
                candidates.Add(new UpstreamCandidate(addresses[i].ToString(), probeResults[i], IsPrivate(addresses[i])));
            }

            var selected = SelectCandidate(candidates, preferredIp, out var selectionWarning);
            if (selected is not null)
            {
                var warnings = new List<string>();
                if (vpnSuspected)
                {
                    warnings.Add("Обнаружен активный VPN-интерфейс; для корректной работы хотспота выключите VPN.");
                }

                if (!string.IsNullOrWhiteSpace(selectionWarning))
                {
                    warnings.Add(selectionWarning!);
                }

                return new UpstreamInfo(
                    index,
                    nic.Name,
                    selected,
                    candidates,
                    vpnSuspected,
                    warnings.Count > 0 ? string.Join(" ", warnings) : null);
            }

            if (fallback is null && index >= 0)
            {
                var warnings = new List<string>();
                if (vpnSuspected)
                {
                    warnings.Add("Обнаружен активный VPN-интерфейс; для корректной работы хотспота выключите VPN.");
                }

                if (!string.IsNullOrWhiteSpace(selectionWarning))
                {
                    warnings.Add(selectionWarning!);
                }

                warnings.Add("Не удалось проверить выход в интернет ни с одного IPv4-адреса апстрим-адаптера.");
                fallback = new UpstreamInfo(
                    index,
                    nic.Name,
                    null,
                    candidates,
                    vpnSuspected,
                    string.Join(" ", warnings));
            }
        }

        if (fallback is not null)
        {
            return fallback;
        }

        return new UpstreamInfo(
            -1,
            string.Empty,
            null,
            Array.Empty<UpstreamCandidate>(),
            vpnSuspected,
            vpnSuspected
                ? "Обнаружен активный VPN-интерфейс; выключите VPN. Не найден активный апстрим-адаптер с IPv4-шлюзом."
                : "Не найден активный апстрим-адаптер с IPv4-шлюзом.");
    }

    /// <summary>
    /// Picks an outbound candidate. A manual address has priority when it exists and passes the TCP probe;
    /// otherwise the public address that passes the probe is selected and a warning is returned.
    /// </summary>
    public static string? SelectCandidate(IEnumerable<UpstreamCandidate> candidates, string? manualIp, out string? warning)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var list = candidates as IList<UpstreamCandidate> ?? candidates.ToList();
        warning = null;

        var manual = NormalizeIp(manualIp);
        if (manual is not null)
        {
            var manualCandidate = list.FirstOrDefault(c => string.Equals(c.IpAddress, manual, StringComparison.OrdinalIgnoreCase));
            if (manualCandidate is { TcpProbeOk: true })
            {
                return manualCandidate.IpAddress;
            }

            if (manualCandidate is null)
            {
                warning = $"Выбранный вручную IP {manual} не найден на апстрим-адаптере.";
            }
            else
            {
                warning = $"Выбранный вручную IP {manual} не прошёл проверку выхода в интернет.";
            }
        }

        var automatic = list
            .Where(c => c.TcpProbeOk)
            .OrderBy(c => c.IsPrivate ? 1 : 0)
            .Select(c => c.IpAddress)
            .FirstOrDefault();
        if (automatic is null)
        {
            warning = string.IsNullOrEmpty(warning) ? null : warning + " Автоматический выбор также не дал результата.";
            return null;
        }

        if (manual is not null)
        {
            warning += $" Выбран автоматический вариант: {automatic}.";
        }

        return automatic;
    }

    private static string? NormalizeIp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return IPAddress.TryParse(value.Trim(), out var parsed) && parsed.AddressFamily == AddressFamily.InterNetwork
            ? parsed.ToString()
            : value.Trim();
    }

    private async Task<bool> ProbeAsync(IPAddress localAddress, CancellationToken cancellationToken)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.Bind(new IPEndPoint(localAddress, 0));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_probeTimeout);
            await socket.ConnectAsync(new IPEndPoint(_probeAddress, _probePort), timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool HasIPv4Gateway(NetworkInterface nic)
        => nic.GetIPProperties().GatewayAddresses
            .Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));

    private static bool IsVpnLike(NetworkInterface nic)
    {
        if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
        {
            return true;
        }

        var text = (nic.Name + " " + nic.Description).ToLowerInvariant();
        return VpnKeywords.Any(k => text.Contains(k, StringComparison.Ordinal));
    }

    private static bool IsApipa(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes[0] == 169 && bytes[1] == 254;
    }

    public static bool IsPrivate(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        if (bytes.Length != 4)
        {
            return true;
        }

        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            || (bytes[0] == 192 && bytes[1] == 168)
            || (bytes[0] == 169 && bytes[1] == 254)
            || bytes[0] == 127;
    }
}

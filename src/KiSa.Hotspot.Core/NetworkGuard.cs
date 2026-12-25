using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace KiSa.Hotspot.Core;

public sealed record AdapterSnapshot(
    int InterfaceIndex,
    string InterfaceName,
    string Status,
    IReadOnlyList<string> UnicastIpv4,
    IReadOnlyList<string> Gateways);

/// <summary>
/// Read-only snapshot of the upstream adapter configuration. The application never writes network
/// settings; the guard only verifies that IP addresses, prefixes, gateways and adapter state did
/// not change while the engine was starting.
/// </summary>
public sealed class NetworkGuard : INetworkGuard
{
    public AdapterSnapshot? CaptureAdapter(int interfaceIndex, string interfaceName)
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                var properties = nic.GetIPProperties();
                int index;
                try
                {
                    index = properties.GetIPv4Properties()?.Index ?? -1;
                }
                catch (Exception)
                {
                    index = -1;
                }

                var matchByIndex = interfaceIndex >= 0 && index == interfaceIndex;
                var matchByName = string.Equals(nic.Name, interfaceName, StringComparison.OrdinalIgnoreCase);
                if (!matchByIndex && !matchByName)
                {
                    continue;
                }

                var addresses = properties.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Where(a => !IPAddress.IsLoopback(a.Address))
                    .Select(a => FormatAddress(a))
                    .OrderBy(a => a, StringComparer.Ordinal)
                    .ToArray();
                var gateways = properties.GatewayAddresses
                    .Select(g => g.Address)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))
                    .Select(a => a.ToString())
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(a => a, StringComparer.Ordinal)
                    .ToArray();
                return new AdapterSnapshot(index, nic.Name, nic.OperationalStatus.ToString(), addresses, gateways);
            }
        }
        catch (Exception)
        {
            return null;
        }

        return null;
    }

    public IReadOnlyList<string> FindChanges(AdapterSnapshot before, AdapterSnapshot after)
    {
        var changes = new List<string>();
        if (before.InterfaceIndex != after.InterfaceIndex)
        {
            changes.Add($"ifIndex {before.InterfaceIndex} -> {after.InterfaceIndex}");
        }

        if (!string.Equals(before.InterfaceName, after.InterfaceName, StringComparison.OrdinalIgnoreCase))
        {
            changes.Add($"адаптер «{before.InterfaceName}» -> «{after.InterfaceName}»");
        }

        if (!string.Equals(before.Status, after.Status, StringComparison.Ordinal))
        {
            changes.Add($"состояние {before.Status} -> {after.Status}");
        }

        if (!before.UnicastIpv4.SequenceEqual(after.UnicastIpv4, StringComparer.Ordinal))
        {
            changes.Add($"IPv4: [{string.Join(", ", before.UnicastIpv4)}] -> [{string.Join(", ", after.UnicastIpv4)}]");
        }

        if (!before.Gateways.SequenceEqual(after.Gateways, StringComparer.Ordinal))
        {
            changes.Add($"шлюзы: [{string.Join(", ", before.Gateways)}] -> [{string.Join(", ", after.Gateways)}]");
        }

        return changes;
    }

    private static string FormatAddress(UnicastIPAddressInformation info)
    {
        try
        {
            return $"{info.Address}/{info.PrefixLength}";
        }
        catch (Exception)
        {
            return info.Address.ToString();
        }
    }
}

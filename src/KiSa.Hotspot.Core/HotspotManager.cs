using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;

namespace KiSa.Hotspot.Core;

public sealed class HotspotManager : IHotspotManager
{
    public HotspotStatus GetStatus()
    {
        try
        {
            var manager = CreateManager();
            if (manager is null)
            {
                return new HotspotStatus(false, false, null, null, 0, 0, "Нет активного подключения к интернету для мобильного хотспота.");
            }

            var config = manager.GetCurrentAccessPointConfiguration();
            var clients = GetClientsCore(manager);
            var clientCount = Math.Max(clients.Count, (int)manager.ClientCount);
            var maxClientCount = (int)manager.MaxClientCount;
            var message = manager.TetheringOperationalState == TetheringOperationalState.On
                ? "Мобильный хотспот включён."
                : "Мобильный хотспот выключен.";
            return new HotspotStatus(
                true,
                manager.TetheringOperationalState == TetheringOperationalState.On,
                config.Ssid,
                config.Band.ToString(),
                clientCount,
                maxClientCount,
                message);
        }
        catch (Exception ex)
        {
            return new HotspotStatus(false, false, null, null, 0, 0, "Ошибка доступа к мобильному хотспоту: " + ex.Message);
        }
    }

    public async Task<HotspotStatus> StartAsync()
    {
        try
        {
            var manager = CreateManager();
            if (manager is null)
            {
                return new HotspotStatus(false, false, null, null, 0, 0, "Нет активного подключения к интернету для мобильного хотспота.");
            }

            if (manager.TetheringOperationalState != TetheringOperationalState.On)
            {
                var result = await manager.StartTetheringAsync();
                if (result.Status != TetheringOperationStatus.Success)
                {
                    return new HotspotStatus(false, false, null, null, 0, 0, "Не удалось включить мобильный хотспот: " + result.Status);
                }

                await Task.Delay(1500);
            }

            return GetStatus();
        }
        catch (Exception ex)
        {
            return new HotspotStatus(false, false, null, null, 0, 0, "Ошибка включения мобильного хотспота: " + ex.Message);
        }
    }

    public async Task<HotspotStatus> StopAsync()
    {
        try
        {
            var manager = CreateManager();
            if (manager is null)
            {
                return new HotspotStatus(false, false, null, null, 0, 0, "Нет активного подключения к интернету для мобильного хотспота.");
            }

            if (manager.TetheringOperationalState == TetheringOperationalState.On)
            {
                var result = await manager.StopTetheringAsync();
                if (result.Status != TetheringOperationStatus.Success)
                {
                    return new HotspotStatus(false, false, null, null, 0, 0, "Не удалось выключить мобильный хотспот: " + result.Status);
                }

                await Task.Delay(1000);
            }

            return GetStatus();
        }
        catch (Exception ex)
        {
            return new HotspotStatus(false, false, null, null, 0, 0, "Ошибка выключения мобильного хотспота: " + ex.Message);
        }
    }

    public IReadOnlyList<HotspotClient> GetClients()
    {
        try
        {
            var manager = CreateManager();
            return manager is null ? Array.Empty<HotspotClient>() : GetClientsCore(manager);
        }
        catch (Exception)
        {
            return Array.Empty<HotspotClient>();
        }
    }

    private static NetworkOperatorTetheringManager? CreateManager()
    {
        var profile = NetworkInformation.GetInternetConnectionProfile();
        return profile is null ? null : NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
    }

    private static IReadOnlyList<HotspotClient> GetClientsCore(NetworkOperatorTetheringManager manager)
    {
        try
        {
            return manager.GetTetheringClients()
                .Select(c => new HotspotClient(
                    c.MacAddress ?? string.Empty,
                    c.HostNames is null ? Array.Empty<string>() : c.HostNames.Select(h => h.ToString()).ToArray()))
                .ToArray();
        }
        catch (Exception)
        {
            return Array.Empty<HotspotClient>();
        }
    }
}

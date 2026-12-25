using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KiSa.Hotspot.Core;

public interface IUpstreamResolver
{
    Task<UpstreamInfo> ResolveAsync(string? preferredIp, CancellationToken cancellationToken = default);
}

public interface IHotspotManager
{
    HotspotStatus GetStatus();

    Task<HotspotStatus> StartAsync();

    Task<HotspotStatus> StopAsync();

    IReadOnlyList<HotspotClient> GetClients();
}

public interface IDriverChecker
{
    DriverStatus Check();
}

public interface INetworkGuard
{
    AdapterSnapshot? CaptureAdapter(int interfaceIndex, string interfaceName);

    IReadOnlyList<string> FindChanges(AdapterSnapshot before, AdapterSnapshot after);
}

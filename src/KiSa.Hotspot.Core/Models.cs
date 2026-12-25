namespace KiSa.Hotspot.Core;

public sealed record UpstreamCandidate(
    string IpAddress,
    bool TcpProbeOk,
    bool IsPrivate);

public sealed record UpstreamInfo(
    int InterfaceIndex,
    string InterfaceName,
    string? SelectedIp,
    IReadOnlyList<UpstreamCandidate> Candidates,
    bool VpnSuspected,
    string? Warning);

public sealed record HotspotStatus(
    bool Available,
    bool IsOn,
    string? Ssid,
    string? Band,
    int ClientCount,
    int MaxClientCount,
    string Message);

public sealed record HotspotClient(
    string MacAddress,
    IReadOnlyList<string> HostNames);

public sealed record DriverStatus(
    bool Installed,
    bool Running,
    string Message);

public enum EngineState
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Faulted,
}

public sealed record EngineStatus(
    EngineState State,
    string Message,
    string? UpstreamIp,
    string? HotspotSsid,
    int Clients,
    long OutRewritten,
    long InRewritten);

public enum StartupMode
{
    Off,
    On,
    LastState,
}

public sealed class AppSettings
{
    /// <summary>Null or empty = automatic upstream selection; otherwise a manual IPv4 address.</summary>
    public string? ManualUpstreamIp { get; set; }

    /// <summary>Optional local IPv4 address (for example, an intranet host) checked only by diagnostics.</summary>
    public string? LocalProbeAddress { get; set; }

    /// <summary>Запускать трей при входе в Windows и движок при старте службы.</summary>
    public bool StartWithWindows { get; set; } = true;

    /// <summary>Режим запуска движка при старте службы, если StartWithWindows включён.</summary>
    public StartupMode StartupMode { get; set; } = StartupMode.On;
}

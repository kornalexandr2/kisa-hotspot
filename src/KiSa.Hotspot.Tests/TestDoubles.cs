using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KiSa.Hotspot.Core;

namespace KiSa.Hotspot.Tests;

internal sealed class TempLog : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kisa-hotspot-test-" + Guid.NewGuid().ToString("N") + ".log");
    public AppLog Log { get; }

    public TempLog()
    {
        Log = new AppLog(Path);
    }

    public void Dispose()
    {
        Log.Dispose();
        try
        {
            File.Delete(Path);
        }
        catch (Exception)
        {
        }
    }
}

internal sealed class FakeUpstreamResolver : IUpstreamResolver
{
    public UpstreamInfo Result { get; set; }
    public string? LastPreferredIp { get; private set; }
    public int Calls { get; private set; }

    public FakeUpstreamResolver(UpstreamInfo result)
    {
        Result = result;
    }

    public Task<UpstreamInfo> ResolveAsync(string? preferredIp, CancellationToken cancellationToken = default)
    {
        Calls++;
        LastPreferredIp = preferredIp;
        return Task.FromResult(Result);
    }
}

internal sealed class FakeHotspotManager : IHotspotManager
{
    public HotspotStatus Status { get; set; }
    public IReadOnlyList<HotspotClient> Clients { get; set; } = Array.Empty<HotspotClient>();
    public int StartCalls { get; private set; }
    public int StopCalls { get; private set; }
    public Exception? StartException { get; set; }

    public FakeHotspotManager(HotspotStatus? initial = null)
    {
        Status = initial ?? On();
    }

    public static HotspotStatus On() => new(true, true, "TEST-SSID", "TwoPointFourGigahertz", 1, 8, "Мобильный хотспот включён.");

    public static HotspotStatus Off() => new(true, false, "TEST-SSID", "TwoPointFourGigahertz", 0, 8, "Мобильный хотспот выключен.");

    public HotspotStatus GetStatus() => Status;

    public Task<HotspotStatus> StartAsync()
    {
        StartCalls++;
        if (StartException is not null)
        {
            throw StartException;
        }

        Status = On() with { ClientCount = 0 };
        return Task.FromResult(Status);
    }

    public Task<HotspotStatus> StopAsync()
    {
        StopCalls++;
        Status = Off();
        return Task.FromResult(Status);
    }

    public IReadOnlyList<HotspotClient> GetClients() => Clients;
}

internal sealed class FakeDriverChecker : IDriverChecker
{
    public DriverStatus Status { get; set; } = new(true, true, "Драйвер WinpkFilter (ndisrd) установлен и работает.");

    public DriverStatus Check() => Status;
}

internal sealed class FakeNatManager : INatManager
{
    public bool IsRunning { get; private set; }
    public int StartCalls { get; private set; }
    public int StopCalls { get; private set; }
    public int DisposeCalls { get; private set; }
    public UpstreamInfo? LastUpstream { get; private set; }
    public IReadOnlyCollection<string>? LastIcsCandidates { get; private set; }
    public Exception? StartException { get; set; }
    public NatCounters Counters { get; set; } = new(0, 0, 0, 0, 0, 0);

    public Task StartAsync(UpstreamInfo upstream, IReadOnlyCollection<string> icsCandidateIps, CancellationToken cancellationToken = default)
    {
        StartCalls++;
        LastUpstream = upstream;
        LastIcsCandidates = icsCandidateIps;
        if (StartException is not null)
        {
            throw StartException;
        }

        IsRunning = true;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        StopCalls++;
        IsRunning = false;
        return Task.CompletedTask;
    }

    public NatCounters GetCounters() => Counters;

    public void Dispose()
    {
        DisposeCalls++;
        IsRunning = false;
    }
}

internal sealed class FakeNetworkGuard : INetworkGuard
{
    private readonly NetworkGuard _comparer = new();

    public AdapterSnapshot? Snapshot { get; set; } = TestData.Snapshot();
    public AdapterSnapshot? AfterSnapshot { get; set; }
    public int CaptureCalls { get; private set; }

    public AdapterSnapshot? CaptureAdapter(int interfaceIndex, string interfaceName)
    {
        CaptureCalls++;
        if (Snapshot is null)
        {
            return null;
        }

        if (CaptureCalls == 1 || AfterSnapshot is null)
        {
            return Snapshot;
        }

        return AfterSnapshot;
    }

    public IReadOnlyList<string> FindChanges(AdapterSnapshot before, AdapterSnapshot after)
        => _comparer.FindChanges(before, after);
}

internal static class TestData
{
    public const string PublicIp = "203.0.113.58";
    public const string SecondaryIp = "10.20.30.40";

    public static AdapterSnapshot Snapshot(
        string status = "Up",
        IReadOnlyList<string>? addresses = null,
        IReadOnlyList<string>? gateways = null)
        => new(
            3,
            "Ethernet",
            status,
            addresses ?? new[] { "10.20.30.40/24", "203.0.113.58/28" },
            gateways ?? new[] { "203.0.113.1" });

    public static UpstreamInfo Upstream(
        string? selected = PublicIp,
        bool vpn = false,
        string? warning = null,
        params UpstreamCandidate[] candidates)
    {
        var list = candidates.Length > 0
            ? candidates
            : new[]
            {
                new UpstreamCandidate(SecondaryIp, false, true),
                new UpstreamCandidate(PublicIp, true, false),
            };
        return new UpstreamInfo(3, "Ethernet", selected, list, vpn, warning);
    }
}

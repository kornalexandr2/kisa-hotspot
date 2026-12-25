using System;
using System.Threading.Tasks;
using KiSa.Hotspot.Core;

namespace KiSa.Hotspot.Tests;

public sealed class HotspotEngineTests
{
    [Fact]
    public async Task StartAsync_MultipleIps_StartsHotspotAndNat_StopRestoresState()
    {
        using var temp = new TempLog();
        var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
        var resolver = new FakeUpstreamResolver(TestData.Upstream());
        var driver = new FakeDriverChecker();
        var nat = new FakeNatManager();
        var guard = new FakeNetworkGuard();
        using var engine = new HotspotEngine(new AppSettings(), temp.Log, resolver, hotspot, driver, nat, guard);

        var started = await engine.StartAsync();

        Assert.Equal(EngineState.Running, started.State);
        Assert.Equal(TestData.PublicIp, started.UpstreamIp);
        Assert.Equal(1, hotspot.StartCalls);
        Assert.Equal(1, nat.StartCalls);
        Assert.Equal(TestData.PublicIp, nat.LastUpstream?.SelectedIp);
        Assert.NotNull(nat.LastIcsCandidates);
        Assert.Contains(TestData.SecondaryIp, nat.LastIcsCandidates!);
        Assert.DoesNotContain(TestData.PublicIp, nat.LastIcsCandidates!);

        var again = await engine.StartAsync();
        Assert.Equal(EngineState.Running, again.State);
        Assert.Equal(1, hotspot.StartCalls);
        Assert.Equal(1, nat.StartCalls);

        var stopped = await engine.StopAsync();

        Assert.Equal(EngineState.Stopped, stopped.State);
        Assert.Equal(1, hotspot.StopCalls);
        Assert.Equal(1, nat.StopCalls);
        Assert.False(nat.IsRunning);

        var stoppedAgain = await engine.StopAsync();
        Assert.Equal(EngineState.Stopped, stoppedAgain.State);
        Assert.Equal(1, hotspot.StopCalls);
        Assert.Equal(1, nat.StopCalls);
    }

    [Fact]
    public async Task StopAsync_HotspotWasOnBeforeStart_StopsHotspot()
    {
        using var temp = new TempLog();
        var hotspot = new FakeHotspotManager(FakeHotspotManager.On());
        var resolver = new FakeUpstreamResolver(TestData.Upstream());
        var driver = new FakeDriverChecker();
        var nat = new FakeNatManager();
        var guard = new FakeNetworkGuard();
        using var engine = new HotspotEngine(new AppSettings(), temp.Log, resolver, hotspot, driver, nat, guard);

        Assert.Equal(EngineState.Running, (await engine.StartAsync()).State);
        Assert.Equal(0, hotspot.StartCalls);
        Assert.Equal(EngineState.Stopped, (await engine.StopAsync()).State);

        Assert.Equal(1, hotspot.StopCalls);
        Assert.Equal(1, nat.StopCalls);
        Assert.False(hotspot.GetStatus().IsOn);
    }

    [Fact]
    public async Task StartAsync_VpnSuspected_FaultsWithoutStartingHotspot()
    {
        using var temp = new TempLog();
        var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
        var resolver = new FakeUpstreamResolver(TestData.Upstream(vpn: true, warning: "Обнаружен активный VPN."));
        var driver = new FakeDriverChecker();
        var nat = new FakeNatManager();
        var guard = new FakeNetworkGuard();
        using var engine = new HotspotEngine(new AppSettings(), temp.Log, resolver, hotspot, driver, nat, guard);

        var status = await engine.StartAsync();

        Assert.Equal(EngineState.Faulted, status.State);
        Assert.Contains("VPN", status.Message);
        Assert.Equal(0, hotspot.StartCalls);
        Assert.Equal(0, nat.StartCalls);
    }

    [Fact]
    public async Task StartAsync_DriverMissing_FaultsWithoutStartingHotspot()
    {
        using var temp = new TempLog();
        var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
        var resolver = new FakeUpstreamResolver(TestData.Upstream());
        var driver = new FakeDriverChecker { Status = new DriverStatus(false, false, "Драйвер не установлен.") };
        var nat = new FakeNatManager();
        var guard = new FakeNetworkGuard();
        using var engine = new HotspotEngine(new AppSettings(), temp.Log, resolver, hotspot, driver, nat, guard);

        var status = await engine.StartAsync();

        Assert.Equal(EngineState.Faulted, status.State);
        Assert.Contains("Драйвер не установлен", status.Message);
        Assert.Contains(WinpkFilterInfo.ProductUrl, status.Message);
        Assert.Equal(0, hotspot.StartCalls);
        Assert.Equal(0, nat.StartCalls);
    }

    [Fact]
    public async Task StartAsync_SingleIp_SkipsDriverAndNat()
    {
        using var temp = new TempLog();
        var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
        var resolver = new FakeUpstreamResolver(TestData.Upstream(
            candidates: new[] { new UpstreamCandidate(TestData.PublicIp, true, false) }));
        var driver = new FakeDriverChecker { Status = new DriverStatus(false, false, "Драйвер не установлен.") };
        var nat = new FakeNatManager();
        var guard = new FakeNetworkGuard();
        using var engine = new HotspotEngine(new AppSettings(), temp.Log, resolver, hotspot, driver, nat, guard);

        var status = await engine.StartAsync();

        Assert.Equal(EngineState.Running, status.State);
        Assert.Contains("не требуется", status.Message);
        Assert.Equal(1, hotspot.StartCalls);
        Assert.Equal(0, nat.StartCalls);
    }

    [Fact]
    public async Task StartAsync_UsesManualUpstreamIpFromSettings()
    {
        using var temp = new TempLog();
        var settings = new AppSettings { ManualUpstreamIp = TestData.SecondaryIp };
        var hotspot = new FakeHotspotManager(FakeHotspotManager.On());
        var resolver = new FakeUpstreamResolver(TestData.Upstream());
        var driver = new FakeDriverChecker();
        var nat = new FakeNatManager();
        var guard = new FakeNetworkGuard();
        using var engine = new HotspotEngine(settings, temp.Log, resolver, hotspot, driver, nat, guard);

        await engine.StartAsync();

        Assert.Equal(TestData.SecondaryIp, resolver.LastPreferredIp);
    }

    [Fact]
    public async Task StartAsync_NatFails_RollsBackHotspotAndNat()
    {
        using var temp = new TempLog();
        var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
        var resolver = new FakeUpstreamResolver(TestData.Upstream());
        var driver = new FakeDriverChecker();
        var nat = new FakeNatManager { StartException = new InvalidOperationException("NAT упал") };
        var guard = new FakeNetworkGuard();
        using var engine = new HotspotEngine(new AppSettings(), temp.Log, resolver, hotspot, driver, nat, guard);

        var status = await engine.StartAsync();

        Assert.Equal(EngineState.Faulted, status.State);
        Assert.Contains("NAT упал", status.Message);
        Assert.Equal(1, hotspot.StartCalls);
        Assert.Equal(1, hotspot.StopCalls);
        Assert.Equal(1, nat.StartCalls);
        Assert.Equal(1, nat.StopCalls);
        Assert.False(hotspot.GetStatus().IsOn);
    }

    [Fact]
    public async Task StartAsync_UpstreamChangedDuringStart_RollsBack()
    {
        using var temp = new TempLog();
        var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
        var resolver = new FakeUpstreamResolver(TestData.Upstream());
        var driver = new FakeDriverChecker();
        var nat = new FakeNatManager();
        var guard = new FakeNetworkGuard
        {
            AfterSnapshot = TestData.Snapshot(addresses: new[] { TestData.PublicIp + "/28" }),
        };
        using var engine = new HotspotEngine(new AppSettings(), temp.Log, resolver, hotspot, driver, nat, guard);

        var status = await engine.StartAsync();

        Assert.Equal(EngineState.Faulted, status.State);
        Assert.Contains("изменились", status.Message);
        Assert.Equal(1, hotspot.StopCalls);
        Assert.Equal(1, nat.StopCalls);
    }

    [Fact]
    public async Task RefreshStatusAsync_Running_UpdatesCountersAndClients()
    {
        using var temp = new TempLog();
        var hotspot = new FakeHotspotManager(FakeHotspotManager.On());
        var resolver = new FakeUpstreamResolver(TestData.Upstream());
        var driver = new FakeDriverChecker();
        var nat = new FakeNatManager();
        var guard = new FakeNetworkGuard();
        using var engine = new HotspotEngine(new AppSettings(), temp.Log, resolver, hotspot, driver, nat, guard);
        await engine.StartAsync();
        hotspot.Status = FakeHotspotManager.On() with { ClientCount = 3 };
        nat.Counters = new NatCounters(400, 150, 230, 4, 0, 0);

        var status = await engine.RefreshStatusAsync();

        Assert.Equal(EngineState.Running, status.State);
        Assert.Equal(3, status.Clients);
        Assert.Equal(150, status.OutRewritten);
        Assert.Equal(230, status.InRewritten);
        Assert.Contains("сессий 4", status.Message);
        Assert.Contains("исх. 150", status.Message);
        Assert.Contains("вх. 230", status.Message);
    }

    [Fact]
    public async Task RefreshStatusAsync_Stopped_ShowsVpnWarning()
    {
        using var temp = new TempLog();
        var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
        var resolver = new FakeUpstreamResolver(TestData.Upstream(vpn: true, warning: "Обнаружен активный VPN."));
        var driver = new FakeDriverChecker();
        var nat = new FakeNatManager();
        var guard = new FakeNetworkGuard();
        using var engine = new HotspotEngine(new AppSettings(), temp.Log, resolver, hotspot, driver, nat, guard);

        var status = await engine.RefreshStatusAsync();

        Assert.Equal(EngineState.Stopped, status.State);
        Assert.Contains("VPN", status.Message);
    }
}

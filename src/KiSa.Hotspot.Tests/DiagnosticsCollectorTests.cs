using System;
using System.Threading.Tasks;
using KiSa.Hotspot.Core;

namespace KiSa.Hotspot.Tests;

public sealed class DiagnosticsCollectorTests
{
    [Fact]
    public async Task CollectAsync_IncludesStatusesCountersAndClients()
    {
        using var temp = new TempLog();
        var hotspot = new FakeHotspotManager();
        hotspot.Clients = new[]
        {
            new HotspotClient("00-00-5E-00-53-01", new[] { "test-client" }),
        };
        var resolver = new FakeUpstreamResolver(TestData.Upstream(warning: "Тестовое предупреждение"));
        var driver = new FakeDriverChecker();
        var nat = new FakeNatManager { Counters = new NatCounters(100, 40, 55, 2, 0, 3) };
        var collector = new DiagnosticsCollector(hotspot, resolver, driver, nat);
        var settings = new AppSettings { ManualUpstreamIp = TestData.PublicIp, LocalProbeAddress = "127.0.0.1" };
        var engineStatus = new EngineStatus(EngineState.Running, "Хотспот работает", TestData.PublicIp, "TEST-SSID", 1, 40, 55);

        var report = await collector.CollectAsync(settings, engineStatus);

        Assert.Contains("KiSa Hotspot — диагностика", report);
        Assert.Contains("ManualUpstreamIp=" + TestData.PublicIp, report);
        Assert.Contains("Движок: Running", report);
        Assert.Contains("activeMappings=2", report);
        Assert.Contains("fragmentsSkipped=3", report);
        Assert.Contains("selected=" + TestData.PublicIp, report);
        Assert.Contains("test-client", report);
        Assert.Contains("WinpkFilter URL", report);
        Assert.Contains("required=True", report);
        Assert.Contains("Тестовое предупреждение", report);
        Assert.Contains("Локальная проверка", report);
        Assert.Contains("127.0.0.1", report);
        Assert.Equal(TestData.PublicIp, resolver.LastPreferredIp);
    }
}

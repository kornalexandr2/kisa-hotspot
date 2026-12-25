using System;
using System.Threading;
using System.Threading.Tasks;
using KiSa.Hotspot.Core;

namespace KiSa.Hotspot.Tests;

public sealed class IpcTests
{
    [Fact]
    public async Task ClientServer_RoundTripsStatusAndHandlesMultipleConnections()
    {
        var pipeName = "KiSa.Hotspot.Test." + Guid.NewGuid().ToString("N");
        var snapshot = new IpcStatus(
            new EngineStatus(EngineState.Running, "ok", TestData.PublicIp, "TEST-SSID", 1, 12, 34),
            FakeHotspotManager.On(),
            new DriverStatus(true, true, "driver ok"),
            TestData.Upstream(),
            new NatCounters(100, 12, 34, 2, 0, 3),
            new AppSettings { ManualUpstreamIp = TestData.PublicIp, StartWithWindows = false, StartupMode = StartupMode.LastState },
            new[] { new HotspotClient("00-00-5E-00-53-01", new[] { "test-client" }) });
        var handler = new Func<IpcRequest, CancellationToken, Task<IpcResponse>>((request, _) =>
        {
            return Task.FromResult(request.Command == "status"
                ? new IpcResponse(true, Status: snapshot)
                : IpcResponse.Fail("unknown command"));
        });
        await using var server = new IpcServer(pipeName, handler);
        using var cts = new CancellationTokenSource();
        var serverTask = server.RunAsync(cts.Token);
        var client = new IpcClient(pipeName);

        var first = await client.SendAsync(new IpcRequest("status"), connectTimeoutMs: 3000);
        var second = await client.SendAsync(new IpcRequest("ping"), connectTimeoutMs: 3000);

        Assert.True(first.Ok, first.Error);
        Assert.NotNull(first.Status);
        Assert.Equal(EngineState.Running, first.Status!.Engine.State);
        Assert.Equal(TestData.PublicIp, first.Status.Upstream.SelectedIp);
        Assert.Equal(12, first.Status.Nat.OutRewritten);
        Assert.Equal(34, first.Status.Nat.InRewritten);
        Assert.Equal(TestData.PublicIp, first.Status.Settings.ManualUpstreamIp);
        Assert.False(first.Status.Settings.StartWithWindows);
        Assert.Equal(StartupMode.LastState, first.Status.Settings.StartupMode);
        Assert.Single(first.Status.Clients);
        Assert.Equal("00-00-5E-00-53-01", first.Status.Clients[0].MacAddress);
        Assert.Equal("test-client", first.Status.Clients[0].HostNames[0]);

        Assert.False(second.Ok);
        Assert.Contains("unknown", second.Error);

        cts.Cancel();
        await serverTask;
    }

    [Fact]
    public async Task Server_HandlerThrows_ReturnsErrorAndContinuesAccepting()
    {
        var pipeName = "KiSa.Hotspot.Test." + Guid.NewGuid().ToString("N");
        var handler = new Func<IpcRequest, CancellationToken, Task<IpcResponse>>((request, _) =>
        {
            if (request.Command == "bad")
            {
                throw new InvalidOperationException("boom");
            }

            return Task.FromResult(new IpcResponse(true));
        });
        await using var server = new IpcServer(pipeName, handler);
        using var cts = new CancellationTokenSource();
        var serverTask = server.RunAsync(cts.Token);
        var client = new IpcClient(pipeName);

        var bad = await client.SendAsync(new IpcRequest("bad"), connectTimeoutMs: 3000);
        var good = await client.SendAsync(new IpcRequest("ping"), connectTimeoutMs: 3000);

        Assert.False(bad.Ok);
        Assert.Contains("boom", bad.Error);
        Assert.True(good.Ok, good.Error);

        cts.Cancel();
        await serverTask;
    }

    [Fact]
    public async Task Client_WhenServerMissing_ReturnsUnavailableResponse()
    {
        var pipeName = "KiSa.Hotspot.Test.Missing." + Guid.NewGuid().ToString("N");
        var client = new IpcClient(pipeName);

        var response = await client.SendAsync(new IpcRequest("status"), connectTimeoutMs: 200);

        Assert.False(response.Ok);
        Assert.NotNull(response.Error);
        Assert.Contains("не запущена", response.Error);
    }
}

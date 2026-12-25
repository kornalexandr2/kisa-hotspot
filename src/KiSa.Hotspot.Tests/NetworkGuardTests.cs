using KiSa.Hotspot.Core;

namespace KiSa.Hotspot.Tests;

public sealed class NetworkGuardTests
{
    private readonly NetworkGuard _guard = new();

    [Fact]
    public void FindChanges_IdenticalSnapshots_ReturnsEmpty()
    {
        var before = TestData.Snapshot();
        var after = TestData.Snapshot();

        Assert.Empty(_guard.FindChanges(before, after));
    }

    [Fact]
    public void FindChanges_DetectsIpv4AndGatewayChanges()
    {
        var before = TestData.Snapshot();
        var after = TestData.Snapshot(
            addresses: new[] { "203.0.113.58/28" },
            gateways: new[] { "203.0.113.2" });

        var changes = _guard.FindChanges(before, after);

        Assert.Contains(changes, c => c.Contains("IPv4"));
        Assert.Contains(changes, c => c.Contains("шлюзы"));
    }

    [Fact]
    public void FindChanges_DetectsStatusChange()
    {
        var before = TestData.Snapshot();
        var after = TestData.Snapshot(status: "Down");

        var changes = _guard.FindChanges(before, after);

        Assert.Contains(changes, c => c.Contains("состояние"));
    }
}

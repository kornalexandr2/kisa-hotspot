using KiSa.Hotspot.Core;

namespace KiSa.Hotspot.Tests;

public sealed class WinpkFilterRequirementTests
{
    [Fact]
    public void SingleIp_DoesNotRequireCorrectionOrDriver()
    {
        var upstream = TestData.Upstream(candidates: new[]
        {
            new UpstreamCandidate(TestData.PublicIp, true, false),
        });
        var driver = new DriverStatus(false, false, "Драйвер не установлен.");

        Assert.False(WinpkFilterRequirement.IsCorrectionNeeded(upstream));
        Assert.Equal("WinpkFilter: не требуется (один IPv4)", WinpkFilterRequirement.DescribeDriver(upstream, driver));
    }

    [Fact]
    public void MultipleIps_RequireCorrectionAndReportDriverState()
    {
        var upstream = TestData.Upstream();

        Assert.True(WinpkFilterRequirement.IsCorrectionNeeded(upstream));
        Assert.Equal("WinpkFilter: работает", WinpkFilterRequirement.DescribeDriver(upstream, new DriverStatus(true, true, "")));
        Assert.Equal("WinpkFilter: установлен, не запущен", WinpkFilterRequirement.DescribeDriver(upstream, new DriverStatus(true, false, "")));
        Assert.Equal("WinpkFilter: не установлен", WinpkFilterRequirement.DescribeDriver(upstream, new DriverStatus(false, false, "")));
    }

    [Fact]
    public void NoUpstream_DoesNotRequireDriver()
    {
        var upstream = new UpstreamInfo(-1, string.Empty, null, System.Array.Empty<UpstreamCandidate>(), false, "Нет сети");

        Assert.False(WinpkFilterRequirement.IsCorrectionNeeded(upstream));
        Assert.Equal("WinpkFilter: не требуется", WinpkFilterRequirement.DescribeDriver(upstream, new DriverStatus(false, false, "")));
    }
}

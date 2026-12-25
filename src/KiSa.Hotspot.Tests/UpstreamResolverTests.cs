using KiSa.Hotspot.Core;

namespace KiSa.Hotspot.Tests;

public sealed class UpstreamResolverTests
{
    [Fact]
    public void SelectCandidate_Auto_PrefersPublicWorkingAddress()
    {
        var candidates = new[]
        {
            new UpstreamCandidate("10.20.30.40", true, true),
            new UpstreamCandidate("203.0.113.58", true, false),
            new UpstreamCandidate("198.51.100.10", false, false),
        };

        var selected = UpstreamResolver.SelectCandidate(candidates, null, out var warning);

        Assert.Equal("203.0.113.58", selected);
        Assert.Null(warning);
    }

    [Fact]
    public void SelectCandidate_Auto_FallsBackToPrivateWorkingAddress()
    {
        var candidates = new[]
        {
            new UpstreamCandidate("10.20.30.40", true, true),
            new UpstreamCandidate("203.0.113.58", false, false),
        };

        var selected = UpstreamResolver.SelectCandidate(candidates, null, out var warning);

        Assert.Equal("10.20.30.40", selected);
        Assert.Null(warning);
    }

    [Fact]
    public void SelectCandidate_ManualWorkingAddress_IsChosen()
    {
        var candidates = new[]
        {
            new UpstreamCandidate("10.20.30.40", true, true),
            new UpstreamCandidate("203.0.113.58", true, false),
        };

        var selected = UpstreamResolver.SelectCandidate(candidates, "10.20.30.40", out var warning);

        Assert.Equal("10.20.30.40", selected);
        Assert.Null(warning);
    }

    [Fact]
    public void SelectCandidate_ManualMissing_FallsBackAndWarns()
    {
        var candidates = new[]
        {
            new UpstreamCandidate("203.0.113.58", true, false),
        };

        var selected = UpstreamResolver.SelectCandidate(candidates, "192.0.2.99", out var warning);

        Assert.Equal("203.0.113.58", selected);
        Assert.NotNull(warning);
        Assert.Contains("не найден", warning);
        Assert.Contains("203.0.113.58", warning);
    }

    [Fact]
    public void SelectCandidate_ManualFailedProbe_FallsBackAndWarns()
    {
        var candidates = new[]
        {
            new UpstreamCandidate("10.20.30.40", false, true),
            new UpstreamCandidate("203.0.113.58", true, false),
        };

        var selected = UpstreamResolver.SelectCandidate(candidates, "10.20.30.40", out var warning);

        Assert.Equal("203.0.113.58", selected);
        Assert.NotNull(warning);
        Assert.Contains("не прошёл проверку", warning);
    }

    [Fact]
    public void SelectCandidate_NoWorkingAddress_ReturnsNull()
    {
        var candidates = new[]
        {
            new UpstreamCandidate("10.20.30.40", false, true),
            new UpstreamCandidate("203.0.113.58", false, false),
        };

        var selected = UpstreamResolver.SelectCandidate(candidates, null, out var warning);

        Assert.Null(selected);
        Assert.Null(warning);
    }
}

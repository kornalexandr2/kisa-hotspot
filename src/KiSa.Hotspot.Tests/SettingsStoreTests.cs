using System;
using System.IO;
using System.Net;
using KiSa.Hotspot.Core;

namespace KiSa.Hotspot.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kisa-hotspot-tests-" + Guid.NewGuid().ToString("N"));

    public SettingsStoreTests()
    {
        Directory.CreateDirectory(_dir);
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        var store = new SettingsStore(Path.Combine(_dir, "missing.json"));
        var settings = store.Load();
        Assert.Null(settings.ManualUpstreamIp);
        Assert.Null(settings.LocalProbeAddress);
        Assert.True(settings.StartWithWindows);
        Assert.Equal(StartupMode.On, settings.StartupMode);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsSettings()
    {
        var path = Path.Combine(_dir, "nested", "settings.json");
        var store = new SettingsStore(path);
        store.Save(new AppSettings { ManualUpstreamIp = "203.0.113.10", LocalProbeAddress = "192.0.2.10", StartWithWindows = false, StartupMode = StartupMode.LastState });
        var loaded = store.Load();
        Assert.Equal("203.0.113.10", loaded.ManualUpstreamIp);
        Assert.Equal("192.0.2.10", loaded.LocalProbeAddress);
        Assert.False(loaded.StartWithWindows);
        Assert.Equal(StartupMode.LastState, loaded.StartupMode);
        Assert.Contains("\"LastState\"", File.ReadAllText(path));
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Load_CorruptJson_ReturnsDefaults()
    {
        var path = Path.Combine(_dir, "corrupt.json");
        File.WriteAllText(path, "{ not json");
        var settings = new SettingsStore(path).Load();
        Assert.Null(settings.ManualUpstreamIp);
    }

    [Theory]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.254", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.1", true)]
    [InlineData("169.254.10.20", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("203.0.113.10", false)]
    public void IsPrivate_ClassifiesAddresses(string ip, bool expected)
    {
        Assert.Equal(expected, UpstreamResolver.IsPrivate(IPAddress.Parse(ip)));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception)
        {
        }
    }
}

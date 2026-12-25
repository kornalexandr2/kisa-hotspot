using System;
using System.IO;
using KiSa.Hotspot.Core;

namespace KiSa.Hotspot.Tests;

public sealed class AppLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kisa-log-tests-" + Guid.NewGuid().ToString("N"));

    public AppLogTests()
    {
        Directory.CreateDirectory(_dir);
    }

    [Fact]
    public void Write_CreatesFileAndKeepsExistingContent()
    {
        var path = Path.Combine(_dir, "app.log");
        using (var log = new AppLog(path))
        {
            log.Info("first message");
            log.Warn("second message");
        }

        using (var log = new AppLog(path))
        {
            log.Error("third message");
        }

        var text = File.ReadAllText(path);
        Assert.Contains("[INFO] first message", text);
        Assert.Contains("[WARN] second message", text);
        Assert.Contains("[ERROR] third message", text);
    }

    [Fact]
    public void Write_WhenSizeLimitExceeded_RotatesToBackup()
    {
        var path = Path.Combine(_dir, "app.log");
        using (var log = new AppLog(path, maxBytes: 220))
        {
            for (var i = 0; i < 20; i++)
            {
                log.Info("line-" + i + "-" + new string('x', 40));
            }
        }

        var backup = path + ".1";
        Assert.True(File.Exists(path));
        Assert.True(File.Exists(backup));
        Assert.True(new FileInfo(path).Length <= 220);
        Assert.Contains("line-", File.ReadAllText(backup));
        Assert.Contains("line-", File.ReadAllText(path));
        Assert.Contains("[INFO] line-19", File.ReadAllText(path));
    }

    [Fact]
    public void Constructor_OversizeExistingFile_RotatesBeforeOpening()
    {
        var path = Path.Combine(_dir, "app.log");
        File.WriteAllText(path, new string('a', 500));

        using (var log = new AppLog(path, maxBytes: 100))
        {
            log.Info("fresh");
        }

        Assert.True(File.Exists(path + ".1"));
        Assert.True(new FileInfo(path).Length < 500);
        Assert.Contains("fresh", File.ReadAllText(path));
        Assert.Contains("aaaa", File.ReadAllText(path + ".1"));
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var log = new AppLog(Path.Combine(_dir, "app.log"));
        log.Info("once");
        log.Dispose();
        log.Dispose();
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

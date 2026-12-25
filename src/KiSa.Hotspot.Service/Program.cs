using System.Text;
using System.Text.Json;
using KiSa.Hotspot.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KiSa.Hotspot.Service;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length > 0 && string.Equals(args[0], "--service", StringComparison.OrdinalIgnoreCase))
        {
            return await RunServiceHostAsync().ConfigureAwait(false);
        }

        var command = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        switch (command)
        {
            case "install":
                return ServiceInstaller.Install(args.Any(a => string.Equals(a, "--start", StringComparison.OrdinalIgnoreCase)));
            case "uninstall":
                return ServiceInstaller.Uninstall();
            case "serve":
                return await ServeAsync(args.Any(a => string.Equals(a, "--auto", StringComparison.OrdinalIgnoreCase))).ConfigureAwait(false);
            case "ipc":
                return await IpcCommandAsync(args.Length > 1 ? args[1].ToLowerInvariant() : "status").ConfigureAwait(false);
            case "check-driver":
                return CheckDriver();
            case "status":
                return await StatusAsync().ConfigureAwait(false);
            case "run":
                return await RunOnceAsync(args).ConfigureAwait(false);
            case "hotspot-start":
                return await HotspotStartAsync().ConfigureAwait(false);
            case "hotspot-stop":
                return await HotspotStopAsync().ConfigureAwait(false);
            default:
                PrintUsage();
                return 1;
        }
    }

    private static async Task<int> RunServiceHostAsync()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.Services.AddWindowsService(options => options.ServiceName = ServiceInstaller.ServiceName);
        builder.Services.AddSingleton<HotspotWorker>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<HotspotWorker>());
        using var host = builder.Build();
        await host.RunAsync().ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> ServeAsync(bool autoStart)
    {
        if (ServiceInstaller.IsInstalled())
        {
            Console.Error.WriteLine($"Служба «{ServiceInstaller.ServiceName}» уже установлена. Используйте её (ipc ...) или удалите службу перед запуском serve.");
            return 2;
        }

        using var log = new AppLog();
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        await using var runtime = new HotspotServiceRuntime(new SettingsStore(), log);
        await using var server = new IpcServer(IpcConstants.DefaultPipeName, runtime.HandleAsync);
        server.Start();
        var status = await runtime.StartServiceAsync(autoStartEngine: autoStart, cts.Token).ConfigureAwait(false);
        Console.WriteLine($"SERVE pipe={IpcConstants.DefaultPipeName} autoStart={autoStart} engine={status.State} message={status.Message}");
        log.Info($"SERVE_STARTED pipe={IpcConstants.DefaultPipeName} autoStart={autoStart}");
        try
        {
            await Task.Delay(Timeout.Infinite, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        log.Info("SERVE_STOPPED");
        return 0;
    }

    private static async Task<int> IpcCommandAsync(string command)
    {
        var client = new IpcClient();
        var response = await client.SendAsync(new IpcRequest(command)).ConfigureAwait(false);
        Console.WriteLine($"IPC ok={response.Ok}" + (response.Error is not null ? $" error={response.Error}" : string.Empty));
        if (response.Status is { } snapshot)
        {
            Console.WriteLine($"ENGINE state={snapshot.Engine.State} message={snapshot.Engine.Message}");
            Console.WriteLine($"HOTSPOT available={snapshot.Hotspot.Available} on={snapshot.Hotspot.IsOn} ssid={snapshot.Hotspot.Ssid ?? "-"} clients={snapshot.Hotspot.ClientCount}/{snapshot.Hotspot.MaxClientCount}");
            Console.WriteLine($"DRIVER installed={snapshot.Driver.Installed} running={snapshot.Driver.Running} message={snapshot.Driver.Message}");
            Console.WriteLine($"UPSTREAM ifIndex={snapshot.Upstream.InterfaceIndex} if={snapshot.Upstream.InterfaceName} selected={snapshot.Upstream.SelectedIp ?? "-"} manual={snapshot.Settings.ManualUpstreamIp ?? "auto"} vpn={snapshot.Upstream.VpnSuspected}");
            Console.WriteLine($"NAT frames={snapshot.Nat.Frames} outRewritten={snapshot.Nat.OutRewritten} inRewritten={snapshot.Nat.InRewritten} active={snapshot.Nat.ActiveMappings} sendErrors={snapshot.Nat.SendErrors}");
            foreach (var candidate in snapshot.Upstream.Candidates)
            {
                Console.WriteLine($"  CANDIDATE ip={candidate.IpAddress} tcpOk={candidate.TcpProbeOk} private={candidate.IsPrivate}");
            }

            if (!string.IsNullOrWhiteSpace(snapshot.Upstream.Warning))
            {
                Console.WriteLine("WARNING " + snapshot.Upstream.Warning);
            }
        }

        if (response.Settings is { } settings)
        {
            Console.WriteLine("SETTINGS " + JsonSerializer.Serialize(settings, IpcJson.Options));
        }

        if (response.Clients is { } clients)
        {
            Console.WriteLine($"CLIENTS count={clients.Count}");
            foreach (var hotspotClient in clients)
            {
                Console.WriteLine($"  CLIENT mac={hotspotClient.MacAddress} names={string.Join(",", hotspotClient.HostNames)}");
            }
        }

        if (response.Diagnostics is not null)
        {
            Console.WriteLine(response.Diagnostics);
            if (response.ReportPath is not null)
            {
                Console.WriteLine("REPORT " + response.ReportPath);
            }
        }

        return response.Ok ? 0 : 2;
    }

    private static async Task<int> StatusAsync()
    {
        using var log = new AppLog();
        var settings = new SettingsStore().Load();
        var hotspot = new HotspotManager();
        var resolver = new UpstreamResolver();
        var driver = new WinpkFilterDriverChecker();
        var driverStatus = driver.Check();
        var hotspotStatus = hotspot.GetStatus();
        var upstream = await resolver.ResolveAsync(settings.ManualUpstreamIp).ConfigureAwait(false);
        Console.WriteLine($"HOTSPOT available={hotspotStatus.Available} on={hotspotStatus.IsOn} ssid={hotspotStatus.Ssid ?? "-"} clients={hotspotStatus.ClientCount}/{hotspotStatus.MaxClientCount} message={hotspotStatus.Message}");
        Console.WriteLine($"DRIVER installed={driverStatus.Installed} running={driverStatus.Running} message={driverStatus.Message}");
        Console.WriteLine($"UPSTREAM ifIndex={upstream.InterfaceIndex} if={upstream.InterfaceName} selected={upstream.SelectedIp ?? "-"} manual={settings.ManualUpstreamIp ?? "auto"} vpn={upstream.VpnSuspected}");
        foreach (var candidate in upstream.Candidates)
        {
            Console.WriteLine($"  CANDIDATE ip={candidate.IpAddress} tcpOk={candidate.TcpProbeOk} private={candidate.IsPrivate}");
        }

        if (upstream.Warning is not null)
        {
            Console.WriteLine("WARNING " + upstream.Warning);
        }

        log.Info($"status checked: hotspotOn={hotspotStatus.IsOn}, driverRunning={driverStatus.Running}, upstream={upstream.SelectedIp ?? "-"}");
        return 0;
    }

    private static int CheckDriver()
    {
        using var log = new AppLog();
        var status = new WinpkFilterDriverChecker().Check();
        Console.WriteLine($"DRIVER installed={status.Installed} running={status.Running} message={status.Message}");
        return status.Running ? 0 : 2;
    }

    private static async Task<int> RunOnceAsync(string[] args)
    {
        using var log = new AppLog();
        var settings = new SettingsStore().Load();
        var seconds = args.Length > 1 && int.TryParse(args[1], out var parsed) ? parsed : 60;
        using var engine = new HotspotEngine(settings, log);
        var started = await engine.StartAsync().ConfigureAwait(false);
        Console.WriteLine($"ENGINE state={started.State} message={started.Message}");
        if (started.State != EngineState.Running)
        {
            return 1;
        }

        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(2000).ConfigureAwait(false);
            var status = await engine.RefreshStatusAsync().ConfigureAwait(false);
            Console.WriteLine($"STATUS state={status.State} clients={status.Clients} out={status.OutRewritten} in={status.InRewritten} message={status.Message}");
        }

        var stopped = await engine.StopAsync().ConfigureAwait(false);
        Console.WriteLine($"ENGINE state={stopped.State} message={stopped.Message}");
        return 0;
    }

    private static async Task<int> HotspotStartAsync()
    {
        using var log = new AppLog();
        var status = await new HotspotManager().StartAsync().ConfigureAwait(false);
        Console.WriteLine($"HOTSPOT on={status.IsOn} ssid={status.Ssid ?? "-"} message={status.Message}");
        log.Info($"hotspot-start: on={status.IsOn}, message={status.Message}");
        return status.IsOn ? 0 : 1;
    }

    private static async Task<int> HotspotStopAsync()
    {
        using var log = new AppLog();
        var status = await new HotspotManager().StopAsync().ConfigureAwait(false);
        Console.WriteLine($"HOTSPOT on={status.IsOn} message={status.Message}");
        log.Info($"hotspot-stop: on={status.IsOn}, message={status.Message}");
        return !status.IsOn ? 0 : 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Usage: KiSa.Hotspot.Service <command>");
        Console.WriteLine("  status | check-driver | hotspot-start | hotspot-stop | run [seconds]");
        Console.WriteLine("  serve [--auto]        — консольный хост службы (IPC + runtime)");
        Console.WriteLine("  ipc <command>         — отправить команду запущенной службе (status, ping, start, stop, diagnostics, clients)");
        Console.WriteLine("  install [--start]     — установить службу Windows (нужны права администратора)");
        Console.WriteLine("  uninstall             — удалить службу Windows (нужны права администратора)");
    }
}

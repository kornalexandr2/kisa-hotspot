using System;
using System.IO;
using System.Threading.Tasks;
using KiSa.Hotspot.Core;

namespace KiSa.Hotspot.Tests;

public sealed class HotspotServiceRuntimeTests
{
    [Fact]
    public async Task StatusSettingsAndDiagnostics_WorkThroughRuntime()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            var hotspot = new FakeHotspotManager(FakeHotspotManager.On())
            {
                Clients = new[] { new HotspotClient("00-00-5E-00-53-01", new[] { "test-client" }) },
            };
            var resolver = new FakeUpstreamResolver(TestData.Upstream());
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager { Counters = new NatCounters(10, 5, 7, 1, 0, 2) };
            var guard = new FakeNetworkGuard();
            var logsDirectory = Path.Combine(directory, "logs");
            await using var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, logsDirectory);

            var started = await runtime.StartServiceAsync(autoStartEngine: false);
            Assert.Equal(EngineState.Stopped, started.State);

            var status = await runtime.HandleAsync(new IpcRequest("status"));
            Assert.True(status.Ok, status.Error);
            Assert.NotNull(status.Status);
            Assert.Equal(TestData.PublicIp, status.Status!.Upstream.SelectedIp);
            Assert.Single(status.Status.Clients);
            Assert.Equal("test-client", status.Status.Clients[0].HostNames[0]);

            var update = await runtime.HandleAsync(new IpcRequest("settings-update", new AppSettings
            {
                ManualUpstreamIp = TestData.SecondaryIp,
                LocalProbeAddress = "127.0.0.1",
                StartWithWindows = false,
                StartupMode = StartupMode.LastState,
            }));
            Assert.True(update.Ok, update.Error);
            Assert.Equal(TestData.SecondaryIp, update.Settings?.ManualUpstreamIp);
            Assert.Equal("127.0.0.1", update.Settings?.LocalProbeAddress);
            Assert.False(update.Settings?.StartWithWindows);
            Assert.Equal(StartupMode.LastState, update.Settings?.StartupMode);
            Assert.Equal(TestData.SecondaryIp, resolver.LastPreferredIp);
            Assert.Equal(TestData.SecondaryIp, store.Load().ManualUpstreamIp);
            Assert.Equal("127.0.0.1", store.Load().LocalProbeAddress);
            Assert.False(store.Load().StartWithWindows);
            Assert.Equal(StartupMode.LastState, store.Load().StartupMode);

            var invalid = await runtime.HandleAsync(new IpcRequest("settings-update", new AppSettings
            {
                ManualUpstreamIp = "not-an-ip",
            }));
            Assert.False(invalid.Ok);
            Assert.Contains("IPv4", invalid.Error);
            Assert.Equal(TestData.SecondaryIp, store.Load().ManualUpstreamIp);

            var invalidProbe = await runtime.HandleAsync(new IpcRequest("settings-update", new AppSettings
            {
                ManualUpstreamIp = TestData.SecondaryIp,
                LocalProbeAddress = "not-an-ip",
            }));
            Assert.False(invalidProbe.Ok);
            Assert.Contains("локальной проверки", invalidProbe.Error);
            Assert.Equal("127.0.0.1", store.Load().LocalProbeAddress);

            var clients = await runtime.HandleAsync(new IpcRequest("clients"));
            Assert.True(clients.Ok, clients.Error);
            Assert.Single(clients.Clients!);

            var diagnostics = await runtime.HandleAsync(new IpcRequest("diagnostics"));
            Assert.True(diagnostics.Ok, diagnostics.Error);
            Assert.Contains("KiSa Hotspot — диагностика", diagnostics.Diagnostics);
            Assert.Contains("Локальная проверка", diagnostics.Diagnostics);
            Assert.NotNull(diagnostics.ReportPath);
            Assert.StartsWith(logsDirectory, diagnostics.ReportPath);
            Assert.True(File.Exists(diagnostics.ReportPath));

            var ping = await runtime.HandleAsync(new IpcRequest("ping"));
            Assert.True(ping.Ok);

            var unknown = await runtime.HandleAsync(new IpcRequest("does-not-exist"));
            Assert.False(unknown.Ok);
            Assert.Contains("Неизвестная команда", unknown.Error);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task StartStop_ThroughRuntime_WorksAndBlocksManualIpChangeWhileRunning()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
            var resolver = new FakeUpstreamResolver(TestData.Upstream());
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager();
            var guard = new FakeNetworkGuard();
            await using var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"));

            var start = await runtime.HandleAsync(new IpcRequest("start"));
            Assert.True(start.Ok, start.Error);
            Assert.Equal(EngineState.Running, start.Status!.Engine.State);
            Assert.Equal(1, hotspot.StartCalls);
            Assert.Equal(1, nat.StartCalls);

            var resolverCalls = resolver.Calls;
            var statusWhileRunning = await runtime.HandleAsync(new IpcRequest("status"));
            Assert.True(statusWhileRunning.Ok, statusWhileRunning.Error);
            Assert.Equal(EngineState.Running, statusWhileRunning.Status!.Engine.State);
            Assert.Equal(resolverCalls, resolver.Calls);

            var blocked = await runtime.HandleAsync(new IpcRequest("settings-update", new AppSettings
            {
                ManualUpstreamIp = TestData.SecondaryIp,
                StartWithWindows = true,
                StartupMode = StartupMode.On,
            }));
            Assert.False(blocked.Ok);
            Assert.Contains("Остановите хотспот", blocked.Error);

            var stop = await runtime.HandleAsync(new IpcRequest("stop"));
            Assert.True(stop.Ok, stop.Error);
            Assert.Equal(EngineState.Stopped, stop.Status!.Engine.State);
            Assert.Equal(1, hotspot.StopCalls);
            Assert.Equal(1, nat.StopCalls);

            var allowed = await runtime.HandleAsync(new IpcRequest("settings-update", new AppSettings
            {
                ManualUpstreamIp = TestData.SecondaryIp,
                StartWithWindows = true,
                StartupMode = StartupMode.On,
            }));
            Assert.True(allowed.Ok, allowed.Error);
            Assert.Equal(TestData.SecondaryIp, store.Load().ManualUpstreamIp);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task StartServiceAsync_AutoStartEnabled_StartsEngine()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            store.Save(new AppSettings { StartWithWindows = true, StartupMode = StartupMode.On });
            var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
            var resolver = new FakeUpstreamResolver(TestData.Upstream());
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager();
            var guard = new FakeNetworkGuard();
            await using var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"));

            var status = await runtime.StartServiceAsync(autoStartEngine: true);

            Assert.Equal(EngineState.Running, status.State);
            Assert.Equal(1, hotspot.StartCalls);
            Assert.Equal(1, nat.StartCalls);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task StartServiceAsync_StartWithWindowsDisabled_DoesNotStartEngine()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            store.Save(new AppSettings { StartWithWindows = false, StartupMode = StartupMode.On });
            var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
            var resolver = new FakeUpstreamResolver(TestData.Upstream());
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager();
            var guard = new FakeNetworkGuard();
            await using var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"));

            var status = await runtime.StartServiceAsync(autoStartEngine: true);

            Assert.Equal(EngineState.Stopped, status.State);
            Assert.Equal(0, hotspot.StartCalls);
            Assert.Equal(0, nat.StartCalls);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task StartServiceAsync_StartupModeOff_DoesNotStartEngine()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            store.Save(new AppSettings { StartWithWindows = true, StartupMode = StartupMode.Off });
            var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
            var resolver = new FakeUpstreamResolver(TestData.Upstream());
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager();
            var guard = new FakeNetworkGuard();
            await using var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"));

            var status = await runtime.StartServiceAsync(autoStartEngine: true);

            Assert.Equal(EngineState.Stopped, status.State);
            Assert.Equal(0, hotspot.StartCalls);
            Assert.Equal(0, nat.StartCalls);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task StartServiceAsync_StartupModeLastState_RestoresSavedState()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            store.Save(new AppSettings { StartWithWindows = true, StartupMode = StartupMode.LastState });
            var stateStore = new RuntimeStateStore(Path.Combine(directory, "runtime-state.json"));
            stateStore.SaveLastDesiredRunning(true);
            var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
            var resolver = new FakeUpstreamResolver(TestData.Upstream());
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager();
            var guard = new FakeNetworkGuard();
            await using var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"), stateStore);

            var status = await runtime.StartServiceAsync(autoStartEngine: true);

            Assert.Equal(EngineState.Running, status.State);
            Assert.Equal(1, hotspot.StartCalls);
            Assert.Equal(1, nat.StartCalls);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task StartServiceAsync_StartupModeLastState_StaysStoppedWhenSavedStateFalse()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            store.Save(new AppSettings { StartWithWindows = true, StartupMode = StartupMode.LastState });
            var stateStore = new RuntimeStateStore(Path.Combine(directory, "runtime-state.json"));
            stateStore.SaveLastDesiredRunning(false);
            var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
            var resolver = new FakeUpstreamResolver(TestData.Upstream());
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager();
            var guard = new FakeNetworkGuard();
            await using var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"), stateStore);

            var status = await runtime.StartServiceAsync(autoStartEngine: true);

            Assert.Equal(EngineState.Stopped, status.State);
            Assert.Equal(0, hotspot.StartCalls);
            Assert.Equal(0, nat.StartCalls);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task StartStopCommands_PersistDesiredStateForLastStateMode()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            store.Save(new AppSettings { StartWithWindows = true, StartupMode = StartupMode.LastState });
            var stateStore = new RuntimeStateStore(Path.Combine(directory, "runtime-state.json"));
            var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
            var resolver = new FakeUpstreamResolver(TestData.Upstream());
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager();
            var guard = new FakeNetworkGuard();
            await using (var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"), stateStore))
            {
                Assert.Equal(EngineState.Stopped, (await runtime.StartServiceAsync(autoStartEngine: true)).State);
                var started = await runtime.HandleAsync(new IpcRequest("start"));
                Assert.True(started.Ok, started.Error);
                Assert.True(stateStore.LoadLastDesiredRunning());
                var stopped = await runtime.HandleAsync(new IpcRequest("stop"));
                Assert.True(stopped.Ok, stopped.Error);
                Assert.False(stateStore.LoadLastDesiredRunning());
                var startedAgain = await runtime.HandleAsync(new IpcRequest("start"));
                Assert.True(startedAgain.Ok, startedAgain.Error);
                Assert.True(stateStore.LoadLastDesiredRunning());
            }

            await using (var runtime2 = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"), stateStore))
            {
                var restored = await runtime2.StartServiceAsync(autoStartEngine: true);
                Assert.Equal(EngineState.Running, restored.State);
            }
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task ReconcileAsync_UpstreamChanged_RestartsEngineAndNat()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
            var resolver = new FakeUpstreamResolver(TestData.Upstream());
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager();
            var guard = new FakeNetworkGuard();
            await using var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"));

            var started = await runtime.StartServiceAsync(autoStartEngine: true);
            Assert.Equal(EngineState.Running, started.State);
            Assert.Equal(1, hotspot.StartCalls);
            Assert.Equal(1, nat.StartCalls);

            guard.AfterSnapshot = TestData.Snapshot(gateways: new[] { "203.0.113.254" });
            var resolverCallsBefore = resolver.Calls;

            await runtime.ReconcileAsync();

            Assert.Equal(EngineState.Running, runtime.EngineStatus.State);
            Assert.True(resolver.Calls > resolverCallsBefore);
            Assert.Equal(1, nat.StopCalls);
            Assert.Equal(2, nat.StartCalls);
            Assert.Equal(1, hotspot.StopCalls);
            Assert.Equal(2, hotspot.StartCalls);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task ReconcileAsync_FromEventWithVpn_StopsEngineAsFaulted()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
            var resolver = new FakeUpstreamResolver(TestData.Upstream());
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager();
            var guard = new FakeNetworkGuard();
            await using var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"));
            Assert.Equal(EngineState.Running, (await runtime.StartServiceAsync(autoStartEngine: true)).State);

            resolver.Result = TestData.Upstream(vpn: true, warning: "Обнаружен активный VPN.");
            await runtime.ReconcileAsync(fromEvent: true);

            Assert.Equal(EngineState.Faulted, runtime.EngineStatus.State);
            Assert.Contains("VPN", runtime.EngineStatus.Message);
            Assert.True(nat.StopCalls >= 1);
            Assert.Equal(1, hotspot.StopCalls);
            Assert.Equal(1, hotspot.StartCalls);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task ReconcileAsync_ForceRestart_RestartsRunningEngine()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            var hotspot = new FakeHotspotManager(FakeHotspotManager.On());
            var resolver = new FakeUpstreamResolver(TestData.Upstream());
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager();
            var guard = new FakeNetworkGuard();
            await using var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"));
            Assert.Equal(EngineState.Running, (await runtime.StartServiceAsync(autoStartEngine: true)).State);
            Assert.Equal(1, nat.StartCalls);

            await runtime.ReconcileAsync(forceRestart: true);

            Assert.Equal(EngineState.Running, runtime.EngineStatus.State);
            Assert.Equal(1, nat.StopCalls);
            Assert.Equal(2, nat.StartCalls);
            Assert.Equal(1, hotspot.StartCalls);
            Assert.Equal(1, hotspot.StopCalls);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task ReconcileAsync_AfterFailedAutoStart_RetriesWhenNetworkReturns()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            store.Save(new AppSettings { StartWithWindows = true, StartupMode = StartupMode.On });
            var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
            var noNetwork = new UpstreamInfo(
                3,
                "Ethernet",
                null,
                new[] { new UpstreamCandidate(TestData.PublicIp, false, false) },
                false,
                "Нет сети.");
            var resolver = new FakeUpstreamResolver(noNetwork);
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager();
            var guard = new FakeNetworkGuard();
            await using var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"));

            var failed = await runtime.StartServiceAsync(autoStartEngine: true);
            Assert.Equal(EngineState.Faulted, failed.State);
            Assert.Equal(0, nat.StartCalls);

            resolver.Result = TestData.Upstream();
            await runtime.ReconcileAsync();

            Assert.Equal(EngineState.Running, runtime.EngineStatus.State);
            Assert.Equal(1, nat.StartCalls);
            Assert.Equal(1, hotspot.StartCalls);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task ReconcileAsync_AfterExplicitStop_DoesNotRestart()
    {
        var directory = CreateTempDirectory();
        try
        {
            using var log = new AppLog(Path.Combine(directory, "app.log"));
            var store = new SettingsStore(Path.Combine(directory, "settings.json"));
            var hotspot = new FakeHotspotManager(FakeHotspotManager.Off());
            var resolver = new FakeUpstreamResolver(TestData.Upstream());
            var driver = new FakeDriverChecker();
            var nat = new FakeNatManager();
            var guard = new FakeNetworkGuard();
            await using var runtime = new HotspotServiceRuntime(store, log, hotspot, resolver, driver, nat, guard, Path.Combine(directory, "logs"));
            Assert.Equal(EngineState.Running, (await runtime.StartServiceAsync(autoStartEngine: true)).State);
            var stopped = await runtime.HandleAsync(new IpcRequest("stop"));
            Assert.True(stopped.Ok, stopped.Error);

            guard.AfterSnapshot = TestData.Snapshot(gateways: new[] { "203.0.113.254" });
            await runtime.ReconcileAsync();
            await runtime.ReconcileAsync(forceRestart: true);

            Assert.Equal(EngineState.Stopped, runtime.EngineStatus.State);
            Assert.Equal(1, nat.StartCalls);
            Assert.Equal(1, hotspot.StartCalls);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "kisa-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception)
        {
        }
    }
}

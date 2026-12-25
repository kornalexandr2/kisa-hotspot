using System;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace KiSa.Hotspot.Core;

/// <summary>
/// Service-side runtime shared by the Windows service host and the console "serve" mode.
/// Owns the engine, processes named-pipe requests from the tray application and reconciles the
/// engine on network changes / resume from sleep for automatic recovery.
/// </summary>
public sealed class HotspotServiceRuntime : IAsyncDisposable
{
    private static readonly TimeSpan MonitorInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);

    private readonly SettingsStore _settingsStore;
    private readonly AppLog _log;
    private readonly IHotspotManager _hotspot;
    private readonly IUpstreamResolver _resolver;
    private readonly IDriverChecker _driverChecker;
    private readonly INatManager _nat;
    private readonly INetworkGuard _networkGuard;
    private readonly HotspotEngine _engine;
    private readonly DiagnosticsCollector _diagnostics;
    private readonly RuntimeStateStore _stateStore;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _reconcileSignal = new(0, 1);
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;
    private NetworkAddressChangedEventHandler? _addressChangedHandler;
    private NetworkAvailabilityChangedEventHandler? _availabilityChangedHandler;
    private bool _monitorStarted;
    private volatile bool _desiredRunning;
    private DateTime _retryNotBeforeUtc = DateTime.MinValue;
    private string? _lastRetryMessage;
    private bool _disposed;

    public HotspotServiceRuntime(
        SettingsStore settingsStore,
        AppLog log,
        IHotspotManager? hotspot = null,
        IUpstreamResolver? resolver = null,
        IDriverChecker? driverChecker = null,
        INatManager? nat = null,
        INetworkGuard? networkGuard = null,
        string? logsDirectory = null,
        RuntimeStateStore? stateStore = null)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        Settings = settingsStore.Load();
        _hotspot = hotspot ?? new HotspotManager();
        _resolver = resolver ?? new UpstreamResolver();
        _driverChecker = driverChecker ?? new WinpkFilterDriverChecker();
        _nat = nat ?? new WinpkFilterNatManager(log);
        _networkGuard = networkGuard ?? new NetworkGuard();
        _engine = new HotspotEngine(Settings, log, _resolver, _hotspot, _driverChecker, _nat, _networkGuard);
        _diagnostics = new DiagnosticsCollector(_hotspot, _resolver, _driverChecker, _nat, logsDirectory);
        _stateStore = stateStore ?? new RuntimeStateStore(
            Path.Combine(Path.GetDirectoryName(settingsStore.Path) ?? AppPaths.Root, "runtime-state.json"));
    }

    public AppSettings Settings { get; }

    public EngineStatus EngineStatus => _engine.Status;

    public async Task<EngineStatus> StartServiceAsync(bool autoStartEngine, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            _log.Info($"SERVICE_START autoStart={autoStartEngine}");
            EnsureMonitorStarted();
            _retryNotBeforeUtc = DateTime.MinValue;
            _lastRetryMessage = null;
            if (autoStartEngine)
            {
                var shouldStart = ResolveStartupDesired();
                _desiredRunning = shouldStart;
                _log.Info($"SERVICE_STARTUP_POLICY startWithWindows={Settings.StartWithWindows} mode={Settings.StartupMode} desired={shouldStart}");
                if (shouldStart)
                {
                    var status = await _engine.StartAsync(cancellationToken).ConfigureAwait(false);
                    if (status.State == EngineState.Running)
                    {
                        _stateStore.SaveLastDesiredRunning(true);
                    }

                    _log.Info($"SERVICE_AUTOSTART state={status.State} message={status.Message}");
                    return status;
                }
            }

            return _engine.Status;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IpcResponse> HandleAsync(IpcRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Command))
        {
            return IpcResponse.Fail("Пустая команда.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var command = request.Command.Trim().ToLowerInvariant();
            switch (command)
            {
                case "ping":
                    return new IpcResponse(true);
                case "status":
                    return await StatusResponseAsync(true, cancellationToken).ConfigureAwait(false);
                case "start":
                {
                    EnsureMonitorStarted();
                    _desiredRunning = true;
                    _retryNotBeforeUtc = DateTime.MinValue;
                    _lastRetryMessage = null;
                    var status = await _engine.StartAsync(cancellationToken).ConfigureAwait(false);
                    if (status.State == EngineState.Running)
                    {
                        _stateStore.SaveLastDesiredRunning(true);
                    }
                    else
                    {
                        _retryNotBeforeUtc = DateTime.UtcNow.Add(RetryDelay);
                    }

                    var snapshot = await BuildSnapshotAsync(false, cancellationToken).ConfigureAwait(false);
                    var ok = status.State == EngineState.Running;
                    return new IpcResponse(ok, ok ? null : status.Message, snapshot);
                }
                case "stop":
                {
                    _desiredRunning = false;
                    var status = await _engine.StopAsync().ConfigureAwait(false);
                    if (status.State == EngineState.Stopped)
                    {
                        _stateStore.SaveLastDesiredRunning(false);
                    }

                    var snapshot = await BuildSnapshotAsync(false, cancellationToken).ConfigureAwait(false);
                    var ok = status.State == EngineState.Stopped;
                    return new IpcResponse(ok, ok ? null : status.Message, snapshot);
                }
                case "hotspot-start":
                {
                    var status = await _hotspot.StartAsync().ConfigureAwait(false);
                    var snapshot = await BuildSnapshotAsync(false, cancellationToken).ConfigureAwait(false);
                    return new IpcResponse(status.Available && status.IsOn, status.Message, snapshot);
                }
                case "hotspot-stop":
                {
                    var status = await _hotspot.StopAsync().ConfigureAwait(false);
                    var snapshot = await BuildSnapshotAsync(false, cancellationToken).ConfigureAwait(false);
                    return new IpcResponse(status.Available && !status.IsOn, status.Message, snapshot);
                }
                case "clients":
                {
                    var snapshot = await BuildSnapshotAsync(true, cancellationToken).ConfigureAwait(false);
                    return new IpcResponse(true, Status: snapshot, Clients: _hotspot.GetClients());
                }
                case "settings-get":
                {
                    var snapshot = await BuildSnapshotAsync(false, cancellationToken).ConfigureAwait(false);
                    return new IpcResponse(true, Status: snapshot, Settings: CloneSettings());
                }
                case "settings-update":
                    return await UpdateSettingsAsync(request.Settings, cancellationToken).ConfigureAwait(false);
                case "diagnostics":
                {
                    var engineStatus = await _engine.RefreshStatusAsync(cancellationToken).ConfigureAwait(false);
                    var cachedUpstream = engineStatus.State == EngineState.Running ? _engine.LastUpstream : null;
                    var report = await _diagnostics.CollectAsync(Settings, engineStatus, cancellationToken, cachedUpstream).ConfigureAwait(false);
                    var path = _diagnostics.SaveReport(report);
                    var snapshot = await BuildSnapshotAsync(false, cancellationToken).ConfigureAwait(false);
                    _log.Info("DIAGNOSTICS_COLLECTED " + path);
                    return new IpcResponse(true, Status: snapshot, Diagnostics: report, ReportPath: path);
                }
                default:
                    return IpcResponse.Fail($"Неизвестная команда: {request.Command}.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Error($"IPC_COMMAND_FAILED {request.Command}: {ex.Message}");
            return IpcResponse.Fail(ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Reconciles the engine state: restarts it when the upstream adapter/IP/virtual network changed,
    /// and retries starting when a previous start failed while the engine is still desired to run.
    /// Called by the background monitor and directly by tests.
    /// </summary>
    public async Task ReconcileAsync(bool fromEvent = false, bool forceRestart = false, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var state = _engine.Status.State;
            if (state is EngineState.Starting or EngineState.Stopping)
            {
                return;
            }

            if (state == EngineState.Running)
            {
                var reason = forceRestart ? "сон/пробуждение" : _engine.GetUpstreamChangeSummary();
                if (reason is null && fromEvent)
                {
                    var resolved = await _resolver.ResolveAsync(Settings.ManualUpstreamIp, cancellationToken).ConfigureAwait(false);
                    var last = _engine.LastUpstream;
                    if (resolved.VpnSuspected)
                    {
                        reason = "обнаружен активный VPN";
                    }
                    else if (resolved.SelectedIp is null)
                    {
                        reason = resolved.Warning ?? "не удалось выбрать исходящий IP";
                    }
                    else if (last is null
                        || resolved.InterfaceIndex != last.InterfaceIndex
                        || !string.Equals(resolved.SelectedIp, last.SelectedIp, StringComparison.OrdinalIgnoreCase))
                    {
                        reason = $"изменился исходящий IP/адаптер: {(last?.SelectedIp ?? "-")} -> {resolved.SelectedIp}";
                    }
                }

                if (reason is not null)
                {
                    _log.Warn("RECONCILE_RESTART reason=" + reason);
                    await _engine.StopAsync().ConfigureAwait(false);
                    var status = await _engine.StartAsync(cancellationToken).ConfigureAwait(false);
                    if (status.State == EngineState.Running)
                    {
                        _stateStore.SaveLastDesiredRunning(true);
                    }

                    _retryNotBeforeUtc = status.State == EngineState.Running ? DateTime.MinValue : DateTime.UtcNow.Add(RetryDelay);
                    _log.Info($"RECONCILE_RESULT state={status.State} message={status.Message}");
                }

                return;
            }

            if (_desiredRunning && state == EngineState.Faulted && DateTime.UtcNow >= _retryNotBeforeUtc)
            {
                _retryNotBeforeUtc = DateTime.UtcNow.Add(RetryDelay);
                var status = await _engine.StartAsync(cancellationToken).ConfigureAwait(false);
                if (status.State == EngineState.Running)
                {
                    _retryNotBeforeUtc = DateTime.MinValue;
                    _lastRetryMessage = null;
                    _stateStore.SaveLastDesiredRunning(true);
                    _log.Info($"RECONCILE_RETRY_OK selected={status.UpstreamIp ?? "-"}");
                }
                else if (!string.Equals(_lastRetryMessage, status.Message, StringComparison.Ordinal))
                {
                    _lastRetryMessage = status.Message;
                    _log.Warn("RECONCILE_RETRY_WAIT " + status.Message);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void EnsureMonitorStarted()
    {
        if (_monitorStarted || _disposed)
        {
            return;
        }

        _monitorStarted = true;
        var cts = new CancellationTokenSource();
        _monitorCts = cts;
        _addressChangedHandler = (_, _) => SignalReconcile();
        _availabilityChangedHandler = (_, _) => SignalReconcile();
        NetworkChange.NetworkAddressChanged += _addressChangedHandler;
        NetworkChange.NetworkAvailabilityChanged += _availabilityChangedHandler;
        _monitorTask = Task.Run(() => MonitorLoopAsync(cts.Token), CancellationToken.None);
        _log.Info("RECONCILE_MONITOR_STARTED");
    }

    private void SignalReconcile()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _reconcileSignal.Release();
        }
        catch (SemaphoreFullException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task MonitorLoopAsync(CancellationToken cancellationToken)
    {
        var lastTick = DateTime.UtcNow;
        while (!cancellationToken.IsCancellationRequested)
        {
            bool signaled;
            try
            {
                signaled = await _reconcileSignal.WaitAsync(MonitorInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var now = DateTime.UtcNow;
            var gap = now - lastTick;
            lastTick = now;
            var resumedFromSleep = gap > TimeSpan.FromSeconds(30);
            if (resumedFromSleep)
            {
                _log.Info($"RECONCILE_RESUME gapSeconds={(int)gap.TotalSeconds}");
            }

            try
            {
                await ReconcileAsync(signaled, resumedFromSleep, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested && !_disposed)
                {
                    _log.Error("RECONCILE_ERROR " + ex.Message);
                }
            }
        }
    }

    private bool ResolveStartupDesired()
    {
        if (!Settings.StartWithWindows)
        {
            return false;
        }

        return Settings.StartupMode switch
        {
            StartupMode.Off => false,
            StartupMode.On => true,
            StartupMode.LastState => _stateStore.LoadLastDesiredRunning(),
            _ => false,
        };
    }

    private async Task<IpcResponse> UpdateSettingsAsync(AppSettings? incoming, CancellationToken cancellationToken)
    {
        if (incoming is null)
        {
            return IpcResponse.Fail("Не переданы настройки.");
        }

        var manual = string.IsNullOrWhiteSpace(incoming.ManualUpstreamIp) ? null : incoming.ManualUpstreamIp.Trim();
        if (manual is not null)
        {
            if (!IPAddress.TryParse(manual, out var parsed) || parsed.AddressFamily != AddressFamily.InterNetwork)
            {
                return IpcResponse.Fail("Некорректный IPv4-адрес для ручного выбора исходящего IP.");
            }

            manual = parsed.ToString();
        }

        if (_engine.Status.State == EngineState.Running
            && !string.Equals(Settings.ManualUpstreamIp, manual, StringComparison.OrdinalIgnoreCase))
        {
            return IpcResponse.Fail("Остановите хотспот перед сменой исходящего IP.");
        }

        var localProbe = string.IsNullOrWhiteSpace(incoming.LocalProbeAddress) ? null : incoming.LocalProbeAddress.Trim();
        if (localProbe is not null)
        {
            if (!IPAddress.TryParse(localProbe, out var probeParsed) || probeParsed.AddressFamily != AddressFamily.InterNetwork)
            {
                return IpcResponse.Fail("Некорректный IPv4-адрес для локальной проверки.");
            }

            localProbe = probeParsed.ToString();
        }

        if (!Enum.IsDefined(typeof(StartupMode), incoming.StartupMode))
        {
            return IpcResponse.Fail("Некорректный режим запуска при загрузке.");
        }

        Settings.ManualUpstreamIp = manual;
        Settings.LocalProbeAddress = localProbe;
        Settings.StartWithWindows = incoming.StartWithWindows;
        Settings.StartupMode = incoming.StartupMode;
        _settingsStore.Save(Settings);
        _log.Info($"SETTINGS_UPDATED manual={manual ?? "auto"} localProbe={localProbe ?? "-"} startWithWindows={Settings.StartWithWindows} startupMode={Settings.StartupMode}");
        return await StatusResponseAsync(true, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IpcResponse> StatusResponseAsync(bool refreshEngine, CancellationToken cancellationToken)
    {
        var snapshot = await BuildSnapshotAsync(refreshEngine, cancellationToken).ConfigureAwait(false);
        return new IpcResponse(true, Status: snapshot, Settings: snapshot.Settings);
    }

    private async Task<IpcStatus> BuildSnapshotAsync(bool refreshEngine, CancellationToken cancellationToken)
    {
        if (refreshEngine && _engine.Status.State == EngineState.Running)
        {
            await _engine.RefreshStatusAsync(cancellationToken).ConfigureAwait(false);
        }

        var engineStatus = _engine.Status;
        var hotspot = _hotspot.GetStatus();
        var driver = _driverChecker.Check();
        var clients = _hotspot.GetClients();
        var upstream = engineStatus.State == EngineState.Running && _engine.LastUpstream is { } cached
            ? cached
            : await _resolver.ResolveAsync(Settings.ManualUpstreamIp, cancellationToken).ConfigureAwait(false);
        var nat = _nat.GetCounters();
        return new IpcStatus(engineStatus, hotspot, driver, upstream, nat, CloneSettings(), clients);
    }

    private AppSettings CloneSettings() => new()
    {
        ManualUpstreamIp = Settings.ManualUpstreamIp,
        LocalProbeAddress = Settings.LocalProbeAddress,
        StartWithWindows = Settings.StartWithWindows,
        StartupMode = Settings.StartupMode,
    };

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(HotspotServiceRuntime));
        }
    }

    private void StopMonitor()
    {
        try
        {
            _monitorCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        if (_addressChangedHandler is not null)
        {
            NetworkChange.NetworkAddressChanged -= _addressChangedHandler;
            _addressChangedHandler = null;
        }

        if (_availabilityChangedHandler is not null)
        {
            NetworkChange.NetworkAvailabilityChanged -= _availabilityChangedHandler;
            _availabilityChangedHandler = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _desiredRunning = false;
        StopMonitor();
        if (_monitorTask is not null)
        {
            try
            {
                await Task.WhenAny(_monitorTask, Task.Delay(2000)).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }

        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
        }

        try
        {
            _engine.Dispose();
        }
        finally
        {
            _monitorCts?.Dispose();
            _gate.Dispose();
            _reconcileSignal.Dispose();
        }
    }
}

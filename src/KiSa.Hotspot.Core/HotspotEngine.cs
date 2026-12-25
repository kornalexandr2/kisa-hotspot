using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KiSa.Hotspot.Core;

public sealed class HotspotEngine : IDisposable
{
    private readonly IUpstreamResolver _resolver;
    private readonly IHotspotManager _hotspot;
    private readonly IDriverChecker _driverChecker;
    private readonly INatManager _nat;
    private readonly INetworkGuard _networkGuard;
    private readonly AppLog _log;
    private readonly object _sync = new();
    private EngineStatus _status = new(EngineState.Stopped, "Остановлен", null, null, 0, 0, 0);
    private bool _hotspotTurnedOnByEngine;
    private bool _natActive;
    private AdapterSnapshot? _upstreamSnapshot;
    private UpstreamInfo? _lastUpstream;
    private bool _disposed;

    public HotspotEngine(
        AppSettings settings,
        AppLog log,
        IUpstreamResolver? resolver = null,
        IHotspotManager? hotspot = null,
        IDriverChecker? driverChecker = null,
        INatManager? nat = null,
        INetworkGuard? networkGuard = null)
    {
        Settings = settings ?? new AppSettings();
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _resolver = resolver ?? new UpstreamResolver();
        _hotspot = hotspot ?? new HotspotManager();
        _driverChecker = driverChecker ?? new WinpkFilterDriverChecker();
        _nat = nat ?? new WinpkFilterNatManager(log);
        _networkGuard = networkGuard ?? new NetworkGuard();
    }

    public AppSettings Settings { get; }

    /// <summary>Last resolved upstream info; used by status polling while the engine is running.</summary>
    public UpstreamInfo? LastUpstream
    {
        get
        {
            lock (_sync)
            {
                return _lastUpstream;
            }
        }
    }

    public EngineStatus Status
    {
        get
        {
            lock (_sync)
            {
                return _status;
            }
        }
    }

    public async Task<EngineStatus> StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(HotspotEngine));
            }

            if (_status.State is EngineState.Running or EngineState.Starting)
            {
                return _status;
            }

            _status = new EngineStatus(EngineState.Starting, "Запуск...", null, null, 0, 0, 0);
            _hotspotTurnedOnByEngine = false;
            _natActive = false;
            _upstreamSnapshot = null;
        }

        try
        {
            var upstream = await _resolver.ResolveAsync(Settings.ManualUpstreamIp, cancellationToken).ConfigureAwait(false);
            lock (_sync)
            {
                _lastUpstream = upstream;
            }

            if (upstream.VpnSuspected)
            {
                throw new InvalidOperationException(upstream.Warning ?? "Обнаружен активный VPN. Выключите VPN перед запуском.");
            }

            if (upstream.SelectedIp is null)
            {
                throw new InvalidOperationException(upstream.Warning ?? "Не удалось выбрать исходящий IP.");
            }

            var icsCandidates = upstream.Candidates
                .Where(c => !string.Equals(c.IpAddress, upstream.SelectedIp, StringComparison.Ordinal))
                .Select(c => c.IpAddress)
                .ToArray();
            var needNat = icsCandidates.Length > 0;
            if (needNat != WinpkFilterRequirement.IsCorrectionNeeded(upstream))
            {
                throw new InvalidOperationException("Внутренняя ошибка определения необходимости коррекции NAT.");
            }

            if (needNat)
            {
                var driver = _driverChecker.Check();
                if (!driver.Installed || !driver.Running)
                {
                    throw new InvalidOperationException(driver.Message + " Сайт: " + WinpkFilterInfo.ProductUrl + " ; лицензия: " + WinpkFilterInfo.LicensingUrl);
                }
            }

            _upstreamSnapshot = _networkGuard.CaptureAdapter(upstream.InterfaceIndex, upstream.InterfaceName);
            if (_upstreamSnapshot is null)
            {
                _log.Warn($"NETWORK_GUARD_CAPTURE_FAILED ifIndex={upstream.InterfaceIndex} if={upstream.InterfaceName}");
            }

            var before = _hotspot.GetStatus();
            if (!before.IsOn)
            {
                var started = await _hotspot.StartAsync().ConfigureAwait(false);
                if (!started.IsOn)
                {
                    throw new InvalidOperationException(started.Message);
                }

                _hotspotTurnedOnByEngine = true;
            }

            if (needNat)
            {
                await _nat.StartAsync(upstream, icsCandidates, cancellationToken).ConfigureAwait(false);
                _natActive = true;
            }

            VerifyUpstreamUnchanged(upstream);

            var hotspot = _hotspot.GetStatus();
            var prefix = hotspot.IsOn ? "Хотспот работает" : "Хотспот выключен";
            var message = needNat
                ? $"{prefix}, NAT-коррекция включена ({_nat.GetCounters().ActiveMappings} сессий)."
                : $"{prefix}; коррекция NAT не требуется (ICS уже использует выбранный IP).";
            _log.Info($"ENGINE_STARTED selected={upstream.SelectedIp} icsCandidates={string.Join(",", icsCandidates)} needNat={needNat}");
            return SetStatus(new EngineStatus(EngineState.Running, message, upstream.SelectedIp, hotspot.Ssid, hotspot.ClientCount, 0, 0));
        }
        catch (Exception ex)
        {
            _log.Error("ENGINE_START_FAILED " + ex.Message);
            try { await _nat.StopAsync().ConfigureAwait(false); } catch (Exception) { }
            _natActive = false;
            await RestoreHotspotAsync().ConfigureAwait(false);
            _upstreamSnapshot = null;
            return SetStatus(new EngineStatus(EngineState.Faulted, ex.Message, null, null, 0, 0, 0));
        }
    }

    public async Task<EngineStatus> StopAsync()
    {
        lock (_sync)
        {
            if (_status.State is EngineState.Stopped or EngineState.Stopping)
            {
                return _status;
            }

            _status = _status with { State = EngineState.Stopping, Message = "Остановка..." };
        }

        try
        {
            await _nat.StopAsync().ConfigureAwait(false);
            _natActive = false;
            var beforeStop = _hotspot.GetStatus();
            if (beforeStop.Available && beforeStop.IsOn)
            {
                await _hotspot.StopAsync().ConfigureAwait(false);
            }

            _hotspotTurnedOnByEngine = false;
            _upstreamSnapshot = null;
            var hotspot = _hotspot.GetStatus();
            _log.Info("ENGINE_STOPPED");
            return SetStatus(new EngineStatus(EngineState.Stopped, "Остановлен", null, hotspot.Ssid, hotspot.ClientCount, 0, 0));
        }
        catch (Exception ex)
        {
            _log.Error("ENGINE_STOP_FAILED " + ex.Message);
            return SetStatus(new EngineStatus(EngineState.Faulted, ex.Message, null, null, 0, 0, 0));
        }
    }

    public async Task<EngineStatus> RefreshStatusAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (_status.State is EngineState.Starting or EngineState.Stopping)
            {
                return _status;
            }
        }

        var hotspot = _hotspot.GetStatus();
        if (!IsRunning())
        {
            var state = _status.State == EngineState.Faulted ? EngineState.Faulted : EngineState.Stopped;
            if (state == EngineState.Faulted)
            {
                return SetStatus(_status with
                {
                    HotspotSsid = hotspot.Ssid,
                    Clients = hotspot.ClientCount,
                });
            }

            var driver = _driverChecker.Check();
            var upstream = await _resolver.ResolveAsync(Settings.ManualUpstreamIp, cancellationToken).ConfigureAwait(false);
            lock (_sync)
            {
                _lastUpstream = upstream;
            }

            var message = "Остановлен";
            if (upstream.Warning is not null && upstream.VpnSuspected)
            {
                message = upstream.Warning;
            }
            else if (!driver.Running)
            {
                message = driver.Message;
            }
            else if (upstream.Warning is not null)
            {
                message = upstream.Warning;
            }

            return SetStatus(_status with
            {
                State = state,
                Message = message,
                UpstreamIp = upstream.SelectedIp,
                HotspotSsid = hotspot.Ssid,
                Clients = hotspot.ClientCount,
            });
        }

        var counters = _nat.GetCounters();
        var runningMessage = _status.Message;
        if (_natActive)
        {
            var prefix = hotspot.IsOn ? "Хотспот работает" : "Хотспот выключен";
            runningMessage = $"{prefix}, NAT-коррекция: сессий {counters.ActiveMappings}, переписано исх. {counters.OutRewritten}, вх. {counters.InRewritten}.";
        }

        var upstreamChanges = GetUpstreamChangeSummary();
        if (upstreamChanges is not null)
        {
            runningMessage += " Внимание: параметры апстрим-адаптера изменились (" + upstreamChanges + ").";
        }

        return SetStatus(_status with
        {
            Message = runningMessage,
            HotspotSsid = hotspot.Ssid,
            Clients = hotspot.ClientCount,
            OutRewritten = counters.OutRewritten,
            InRewritten = counters.InRewritten,
        });
    }

    private void VerifyUpstreamUnchanged(UpstreamInfo upstream)
    {
        if (_upstreamSnapshot is null)
        {
            return;
        }

        var after = _networkGuard.CaptureAdapter(upstream.InterfaceIndex, upstream.InterfaceName);
        if (after is null)
        {
            throw new InvalidOperationException($"Апстрим-адаптер «{upstream.InterfaceName}» стал недоступен во время запуска.");
        }

        var changes = _networkGuard.FindChanges(_upstreamSnapshot, after);
        if (changes.Count > 0)
        {
            _log.Error("NETWORK_GUARD_CHANGED " + string.Join("; ", changes));
            throw new InvalidOperationException("Параметры апстрим-адаптера изменились во время запуска: " + string.Join("; ", changes));
        }

        _upstreamSnapshot = after;
        _log.Info("NETWORK_GUARD_OK");
    }

    /// <summary>
    /// Returns changed upstream adapter parameters (IPv4/prefixes, gateways, state) or null when
    /// the adapter snapshot is unchanged. Used by status refresh and by the service auto-recovery.
    /// </summary>
    public string? GetUpstreamChangeSummary()
    {
        if (_upstreamSnapshot is null)
        {
            return null;
        }

        var after = _networkGuard.CaptureAdapter(_upstreamSnapshot.InterfaceIndex, _upstreamSnapshot.InterfaceName);
        if (after is null)
        {
            return "апстрим-адаптер не найден";
        }

        var changes = _networkGuard.FindChanges(_upstreamSnapshot, after);
        return changes.Count > 0 ? string.Join("; ", changes) : null;
    }

    private bool IsRunning()
    {
        lock (_sync)
        {
            return _status.State == EngineState.Running;
        }
    }

    private async Task RestoreHotspotAsync()
    {
        if (_hotspotTurnedOnByEngine)
        {
            try { await _hotspot.StopAsync().ConfigureAwait(false); } catch (Exception) { }
        }

        _hotspotTurnedOnByEngine = false;
    }

    private EngineStatus SetStatus(EngineStatus status)
    {
        lock (_sync)
        {
            _status = status;
            return status;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try { StopAsync().GetAwaiter().GetResult(); } catch (Exception) { }
        _nat.Dispose();
    }
}

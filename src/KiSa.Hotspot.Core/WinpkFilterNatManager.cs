using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NdisApiDotNet;

namespace KiSa.Hotspot.Core;

public sealed class WinpkFilterNatOptions
{
    public int ExtPortMin { get; init; } = 35000;
    public int ExtPortMax { get; init; } = 45000;
    public int BatchSize { get; init; } = 64;
}

/// <summary>
/// Stateful SNAT correction over the official WinpkFilter NDIS LWF driver.
/// The driver is installed separately by the user; this class never installs or bundles it.
/// </summary>
public sealed class WinpkFilterNatManager : INatManager
{
    private readonly record struct OutKey(byte Protocol, uint IcsIp, uint RemoteIp, ushort RemotePort, ushort IcsPort);
    private readonly record struct InKey(byte Protocol, uint RemoteIp, ushort RemotePort, ushort ExtPort);

    private sealed class Mapping
    {
        public required byte Protocol { get; init; }
        public required uint IcsIp { get; init; }
        public required uint RemoteIp { get; init; }
        public required ushort RemotePort { get; init; }
        public required ushort IcsPort { get; init; }
        public required ushort ExtPort { get; init; }
        public required OutKey OutKey { get; init; }
        public required InKey InKey { get; init; }
        public DateTime LastSeenUtc { get; set; }
    }

    private readonly AppLog _log;
    private readonly WinpkFilterNatOptions _options;
    private readonly object _gate = new();
    private readonly Dictionary<OutKey, Mapping> _byOutbound = new();
    private readonly Dictionary<InKey, Mapping> _byInbound = new();
    private readonly HashSet<ushort> _usedExtPorts = new();

    private NdisApi? _filter;
    private NetworkAdapter? _adapter;
    private Thread? _thread;
    private ManualResetEvent? _packetEvent;
    private HashSet<uint> _icsIps = new();
    private uint _publicIp;
    private int _nextPort;
    private DateTime _lastCleanupUtc = DateTime.MinValue;
    private volatile bool _running;

    private long _frames;
    private long _outRewritten;
    private long _inRewritten;
    private long _mappingsCreated;
    private long _mappingsExpired;
    private long _sendErrors;
    private long _fragments;
    private long _unsupported;

    public WinpkFilterNatManager(AppLog log, WinpkFilterNatOptions? options = null)
    {
        _log = log;
        _options = options ?? new WinpkFilterNatOptions();
    }

    public bool IsRunning => _running && _thread is { IsAlive: true };

    public Task StartAsync(UpstreamInfo upstream, IReadOnlyCollection<string> icsCandidateIps, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(upstream);
        ArgumentNullException.ThrowIfNull(icsCandidateIps);
        if (upstream.SelectedIp is null)
        {
            throw new InvalidOperationException("Не выбран исходящий IP для коррекции NAT.");
        }

        if (IsRunning)
        {
            return Task.CompletedTask;
        }

        var publicIp = EthernetNatPackets.IpToUInt32(upstream.SelectedIp);
        var candidates = icsCandidateIps
            .Select(EthernetNatPackets.IpToUInt32)
            .Where(ip => ip != publicIp)
            .Distinct()
            .ToHashSet();
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException("Нет альтернативных IPv4-адресов апстрима для коррекции NAT.");
        }

        _publicIp = publicIp;
        _icsIps = candidates;
        _nextPort = Math.Clamp(_options.ExtPortMin, 1024, 65535);
        lock (_gate)
        {
            _byInbound.Clear();
            _byOutbound.Clear();
            _usedExtPorts.Clear();
        }

        _filter = NdisApi.Open();
        if (!_filter.IsDriverLoaded())
        {
            _filter.Dispose();
            _filter = null;
            throw new InvalidOperationException("Драйвер WinpkFilter не загружен.");
        }

        var version = _filter.GetVersion();
        if (version is not null)
        {
            _log.Info("WinpkFilter version " + version);
        }

        var adapters = _filter.GetNetworkAdapters().Where(a => a.IsValid).ToList();
        _adapter = adapters.FirstOrDefault(a => string.Equals(a.FriendlyName, upstream.InterfaceName, StringComparison.OrdinalIgnoreCase))
            ?? adapters.FirstOrDefault(a => string.Equals(a.Name, upstream.InterfaceName, StringComparison.OrdinalIgnoreCase));
        if (_adapter is null)
        {
            _filter.Dispose();
            _filter = null;
            throw new InvalidOperationException($"WinpkFilter не нашёл адаптер «{upstream.InterfaceName}» среди: " + string.Join("; ", adapters.Select(a => a.FriendlyName)));
        }

        // Clear a possible stale tunnel mode left by an abnormal previous process exit (best-effort).
        try { _filter.ResetAdapterMode(_adapter); } catch (Exception) { }

        if (!_filter.SetAdapterMode(_adapter, NdisApiDotNet.Native.NdisApi.MSTCP_FLAGS.MSTCP_FLAG_TUNNEL))
        {
            _filter.Dispose();
            _filter = null;
            _adapter = null;
            throw new InvalidOperationException("Не удалось включить tunnel mode WinpkFilter на адаптере «" + upstream.InterfaceName + "» (нужны права администратора).");
        }

        _packetEvent = new ManualResetEvent(false);
        if (!_filter.SetPacketEvent(_adapter, _packetEvent))
        {
            try { _filter.ResetAdapterMode(_adapter); } catch (Exception) { }
            _filter.Dispose();
            _filter = null;
            _adapter = null;
            _packetEvent.Dispose();
            _packetEvent = null;
            throw new InvalidOperationException("Не удалось установить событие пакетов WinpkFilter.");
        }

        Interlocked.Exchange(ref _frames, 0);
        Interlocked.Exchange(ref _outRewritten, 0);
        Interlocked.Exchange(ref _inRewritten, 0);
        Interlocked.Exchange(ref _mappingsCreated, 0);
        Interlocked.Exchange(ref _mappingsExpired, 0);
        Interlocked.Exchange(ref _sendErrors, 0);
        Interlocked.Exchange(ref _fragments, 0);
        Interlocked.Exchange(ref _unsupported, 0);

        _running = true;
        var filter = _filter;
        var adapter = _adapter;
        var packetEvent = _packetEvent;
        _thread = new Thread(() => RunLoop(filter, adapter, packetEvent)) { IsBackground = true, Name = "KiSaHotspot-Nat" };
        _thread.Start();
        _log.Info($"NAT_START adapter={adapter.FriendlyName} public={upstream.SelectedIp} icsCandidates={string.Join(",", icsCandidateIps)} extPorts={_options.ExtPortMin}-{_options.ExtPortMax}");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (!_running && _thread is null)
        {
            return Task.CompletedTask;
        }

        _running = false;
        try { _packetEvent?.Set(); } catch (Exception) { }
        try { _thread?.Join(3000); } catch (Exception) { }
        _thread = null;
        _packetEvent = null;
        _log.Info("NAT_STOP");
        return Task.CompletedTask;
    }

    public NatCounters GetCounters()
    {
        long active;
        lock (_gate)
        {
            active = _byInbound.Count;
        }

        return new NatCounters(
            Interlocked.Read(ref _frames),
            Interlocked.Read(ref _outRewritten),
            Interlocked.Read(ref _inRewritten),
            active,
            Interlocked.Read(ref _sendErrors),
            Interlocked.Read(ref _fragments));
    }

    private unsafe void RunLoop(NdisApi filter, NetworkAdapter adapter, ManualResetEvent packetEvent)
    {
        try
        {
            var batchSize = (uint)Math.Clamp(_options.BatchSize, 1, 256);
            var request = filter.CreateEthMRequest(batchSize);
            request->hAdapterHandle = adapter.Handle;
            while (_running)
            {
                packetEvent.WaitOne(100);
                if (!_running)
                {
                    break;
                }

                while (_running && filter.ReadPackets(request))
                {
                    var count = (int)request->dwPacketsSuccess;
                    if (count <= 0)
                    {
                        break;
                    }

                    for (var i = 0; i < count; i++)
                    {
                        ProcessPacket(request->EthPackets[i].Buffer);
                    }

                    if (!filter.SendPackets(request))
                    {
                        var errors = Interlocked.Increment(ref _sendErrors);
                        if (errors <= 20 || errors % 500 == 0)
                        {
                            _log.Error($"NAT_SEND_ERROR count={errors}");
                        }
                    }
                }

                packetEvent.Reset();
            }
        }
        catch (Exception ex)
        {
            if (_running)
            {
                _log.Error("NAT_LOOP_ERROR " + ex.GetType().Name + ": " + ex.Message);
            }
        }
        finally
        {
            _running = false;
            try { filter.ResetPacketEvent(adapter); } catch (Exception) { }
            try { filter.ResetAdapterMode(adapter); } catch (Exception ex) { _log.Error("NAT_RESET_MODE_ERROR " + ex.Message); }
            try { filter.Dispose(); } catch (Exception) { }
            var counters = GetCounters();
            _log.Info($"NAT_STOPPED frames={counters.Frames} outRewritten={counters.OutRewritten} inRewritten={counters.InRewritten} active={counters.ActiveMappings} sendErrors={counters.SendErrors} fragments={counters.FragmentsSkipped}");
        }
    }

    private unsafe void ProcessPacket(IntPtr bufferPtr)
    {
        if (bufferPtr == IntPtr.Zero)
        {
            return;
        }

        var buffer = (NdisApiDotNet.Native.NdisApi.INTERMEDIATE_BUFFER*)bufferPtr;
        var length = (int)buffer->m_Length;
        if (length <= 14 || length > 0xFFFF)
        {
            return;
        }

        Interlocked.Increment(ref _frames);
        var frame = new Span<byte>(buffer->m_IBuffer, length);
        if (!EthernetNatPackets.TryParse(frame, out var info))
        {
            return;
        }

        var outbound = (buffer->m_dwDeviceFlags & NdisApiDotNet.Native.NdisApi.PACKET_FLAG.PACKET_FLAG_ON_SEND) != 0;
        if (outbound)
        {
            ProcessOutbound(frame, info);
        }
        else
        {
            ProcessInbound(frame, info);
        }
    }

    private void ProcessOutbound(Span<byte> frame, in EthernetIpv4Info info)
    {
        if (info.IsFragment)
        {
            Interlocked.Increment(ref _fragments);
            return;
        }

        if (!_icsIps.Contains(info.SrcIp) || (info.DstIp & 0xFFFFFF00) == (info.SrcIp & 0xFFFFFF00) || info.DstIp == _publicIp)
        {
            return;
        }

        var ihl = info.HeaderLength;
        var total = info.TotalLength;
        if (info.Protocol == EthernetNatPackets.ProtocolTcp)
        {
            if (total < ihl + 20)
            {
                return;
            }

            var icsPort = EthernetNatPackets.ReadUInt16(frame, info.IpOffset, ihl);
            var remotePort = EthernetNatPackets.ReadUInt16(frame, info.IpOffset, ihl + 2);
            var mapping = GetOrCreateMapping(EthernetNatPackets.ProtocolTcp, info.SrcIp, info.DstIp, remotePort, icsPort);
            if (mapping is null)
            {
                return;
            }

            EthernetNatPackets.Rewrite(frame, info, _publicIp, info.DstIp, newSrcPort: mapping.ExtPort);
            var count = Interlocked.Increment(ref _outRewritten);
            if (count <= 20 || count % 2000 == 0)
            {
                _log.Info($"NAT_OUT #{count} tcp {EthernetNatPackets.UInt32ToIp(info.SrcIp)}:{icsPort} -> {EthernetNatPackets.UInt32ToIp(_publicIp)}:{mapping.ExtPort} remote={EthernetNatPackets.UInt32ToIp(info.DstIp)}:{remotePort}");
            }
        }
        else if (info.Protocol == EthernetNatPackets.ProtocolUdp)
        {
            if (total < ihl + 8)
            {
                return;
            }

            var icsPort = EthernetNatPackets.ReadUInt16(frame, info.IpOffset, ihl);
            var remotePort = EthernetNatPackets.ReadUInt16(frame, info.IpOffset, ihl + 2);
            var mapping = GetOrCreateMapping(EthernetNatPackets.ProtocolUdp, info.SrcIp, info.DstIp, remotePort, icsPort);
            if (mapping is null)
            {
                return;
            }

            EthernetNatPackets.Rewrite(frame, info, _publicIp, info.DstIp, newSrcPort: mapping.ExtPort);
            Interlocked.Increment(ref _outRewritten);
        }
        else if (info.Protocol == EthernetNatPackets.ProtocolIcmp)
        {
            if (total < ihl + 8 || frame[info.IpOffset + ihl] != 8 || frame[info.IpOffset + ihl + 1] != 0)
            {
                Interlocked.Increment(ref _unsupported);
                return;
            }

            var icsId = EthernetNatPackets.ReadUInt16(frame, info.IpOffset, ihl + 4);
            var mapping = GetOrCreateMapping(EthernetNatPackets.ProtocolIcmp, info.SrcIp, info.DstIp, 0, icsId);
            if (mapping is null)
            {
                return;
            }

            EthernetNatPackets.Rewrite(frame, info, _publicIp, info.DstIp, newIcmpId: mapping.ExtPort);
            Interlocked.Increment(ref _outRewritten);
        }
        else
        {
            Interlocked.Increment(ref _unsupported);
        }
    }

    private void ProcessInbound(Span<byte> frame, in EthernetIpv4Info info)
    {
        if (info.IsFragment)
        {
            Interlocked.Increment(ref _fragments);
            return;
        }

        if (info.DstIp != _publicIp)
        {
            return;
        }

        var ihl = info.HeaderLength;
        var total = info.TotalLength;
        Mapping? mapping;
        if (info.Protocol == EthernetNatPackets.ProtocolTcp)
        {
            if (total < ihl + 20)
            {
                return;
            }

            var remotePort = EthernetNatPackets.ReadUInt16(frame, info.IpOffset, ihl);
            var extPort = EthernetNatPackets.ReadUInt16(frame, info.IpOffset, ihl + 2);
            mapping = GetInboundMapping(new InKey(EthernetNatPackets.ProtocolTcp, info.SrcIp, remotePort, extPort));
        }
        else if (info.Protocol == EthernetNatPackets.ProtocolUdp)
        {
            if (total < ihl + 8)
            {
                return;
            }

            var remotePort = EthernetNatPackets.ReadUInt16(frame, info.IpOffset, ihl);
            var extPort = EthernetNatPackets.ReadUInt16(frame, info.IpOffset, ihl + 2);
            mapping = GetInboundMapping(new InKey(EthernetNatPackets.ProtocolUdp, info.SrcIp, remotePort, extPort));
        }
        else if (info.Protocol == EthernetNatPackets.ProtocolIcmp)
        {
            if (total < ihl + 8 || frame[info.IpOffset + ihl] != 0 || frame[info.IpOffset + ihl + 1] != 0)
            {
                return;
            }

            var extId = EthernetNatPackets.ReadUInt16(frame, info.IpOffset, ihl + 4);
            mapping = GetInboundMapping(new InKey(EthernetNatPackets.ProtocolIcmp, info.SrcIp, 0, extId));
        }
        else
        {
            return;
        }

        if (mapping is null)
        {
            return;
        }

        if (info.Protocol == EthernetNatPackets.ProtocolIcmp)
        {
            EthernetNatPackets.Rewrite(frame, info, info.SrcIp, mapping.IcsIp, newIcmpId: mapping.IcsPort);
        }
        else
        {
            EthernetNatPackets.Rewrite(frame, info, info.SrcIp, mapping.IcsIp, newDstPort: mapping.IcsPort);
        }

        var count = Interlocked.Increment(ref _inRewritten);
        if (count <= 20 || count % 2000 == 0)
        {
            _log.Info($"NAT_IN #{count} proto={mapping.Protocol} remote={EthernetNatPackets.UInt32ToIp(info.SrcIp)}:{mapping.RemotePort} extPort={mapping.ExtPort} -> ics={EthernetNatPackets.UInt32ToIp(mapping.IcsIp)}:{mapping.IcsPort}");
        }
    }

    private Mapping? GetOrCreateMapping(byte protocol, uint icsIp, uint remoteIp, ushort remotePort, ushort icsPort)
    {
        var outKey = new OutKey(protocol, icsIp, remoteIp, remotePort, icsPort);
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            if (_byOutbound.TryGetValue(outKey, out var existing))
            {
                existing.LastSeenUtc = now;
                return existing;
            }

            if (now - _lastCleanupUtc > TimeSpan.FromSeconds(5))
            {
                CleanupExpiredLocked(now);
                _lastCleanupUtc = now;
            }

            var extPortMin = (ushort)Math.Clamp(_options.ExtPortMin, 1024, 65535);
            var extPortMax = (ushort)Math.Clamp(_options.ExtPortMax, extPortMin, 65535);
            var range = extPortMax - extPortMin + 1;
            ushort extPort = 0;
            InKey inKey = default;
            var found = false;
            for (var i = 0; i < range; i++)
            {
                var candidate = _nextPort;
                _nextPort = candidate >= extPortMax ? extPortMin : candidate + 1;
                if (_usedExtPorts.Contains((ushort)candidate))
                {
                    continue;
                }

                var key = new InKey(protocol, remoteIp, remotePort, (ushort)candidate);
                if (_byInbound.ContainsKey(key))
                {
                    continue;
                }

                extPort = (ushort)candidate;
                inKey = key;
                found = true;
                break;
            }

            if (!found)
            {
                return null;
            }

            var mapping = new Mapping
            {
                Protocol = protocol,
                IcsIp = icsIp,
                RemoteIp = remoteIp,
                RemotePort = remotePort,
                IcsPort = icsPort,
                ExtPort = extPort,
                OutKey = outKey,
                InKey = inKey,
                LastSeenUtc = now,
            };
            _byOutbound[outKey] = mapping;
            _byInbound[inKey] = mapping;
            _usedExtPorts.Add(extPort);
            var created = Interlocked.Increment(ref _mappingsCreated);
            if (created <= 30 || created % 200 == 0)
            {
                _log.Info($"NAT_MAP #{created} proto={protocol} ics={EthernetNatPackets.UInt32ToIp(icsIp)}:{icsPort} -> public={EthernetNatPackets.UInt32ToIp(_publicIp)}:{extPort} remote={EthernetNatPackets.UInt32ToIp(remoteIp)}:{remotePort} active={_byInbound.Count}");
            }

            return mapping;
        }
    }

    private Mapping? GetInboundMapping(InKey key)
    {
        lock (_gate)
        {
            if (_byInbound.TryGetValue(key, out var mapping))
            {
                mapping.LastSeenUtc = DateTime.UtcNow;
                return mapping;
            }

            return null;
        }
    }

    private void CleanupExpiredLocked(DateTime now)
    {
        List<Mapping>? expired = null;
        foreach (var mapping in _byInbound.Values)
        {
            var ttl = mapping.Protocol switch
            {
                EthernetNatPackets.ProtocolTcp => TimeSpan.FromSeconds(600),
                EthernetNatPackets.ProtocolIcmp => TimeSpan.FromSeconds(30),
                _ => TimeSpan.FromSeconds(120),
            };
            if (now - mapping.LastSeenUtc > ttl)
            {
                (expired ??= new List<Mapping>()).Add(mapping);
            }
        }

        if (expired is null)
        {
            return;
        }

        foreach (var mapping in expired)
        {
            _byInbound.Remove(mapping.InKey);
            _byOutbound.Remove(mapping.OutKey);
            _usedExtPorts.Remove(mapping.ExtPort);
        }

        Interlocked.Add(ref _mappingsExpired, expired.Count);
    }

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
    }
}

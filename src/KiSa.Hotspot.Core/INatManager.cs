using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KiSa.Hotspot.Core;

public sealed record NatCounters(
    long Frames,
    long OutRewritten,
    long InRewritten,
    long ActiveMappings,
    long SendErrors,
    long FragmentsSkipped);

public interface INatManager : IDisposable
{
    bool IsRunning { get; }

    Task StartAsync(UpstreamInfo upstream, IReadOnlyCollection<string> icsCandidateIps, CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);

    NatCounters GetCounters();
}

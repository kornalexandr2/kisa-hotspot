using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KiSa.Hotspot.Core;

public static class IpcConstants
{
    public const string DefaultPipeName = "KiSa.Hotspot.v1";
}

public sealed record IpcStatus(
    EngineStatus Engine,
    HotspotStatus Hotspot,
    DriverStatus Driver,
    UpstreamInfo Upstream,
    NatCounters Nat,
    AppSettings Settings,
    IReadOnlyList<HotspotClient> Clients);

public sealed record IpcRequest(string Command, AppSettings? Settings = null);

public sealed record IpcResponse(
    bool Ok,
    string? Error = null,
    IpcStatus? Status = null,
    AppSettings? Settings = null,
    IReadOnlyList<HotspotClient>? Clients = null,
    string? Diagnostics = null,
    string? ReportPath = null)
{
    public static IpcResponse Fail(string error) => new(false, Error: error);
}

public static class IpcJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

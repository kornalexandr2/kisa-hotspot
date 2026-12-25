using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KiSa.Hotspot.Core;

/// <summary>
/// Minimal JSON-lines named-pipe server for the tray application. Each connection carries one
/// request and one response; access is granted to LocalSystem, Administrators and authenticated users.
/// </summary>
public sealed class IpcServer : IAsyncDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(45);

    private readonly string _pipeName;
    private readonly Func<IpcRequest, CancellationToken, Task<IpcResponse>> _handler;
    private readonly CancellationTokenSource _disposeCts = new();
    private Task? _loop;

    public IpcServer(string? pipeName, Func<IpcRequest, CancellationToken, Task<IpcResponse>> handler)
    {
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? IpcConstants.DefaultPipeName : pipeName;
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public string PipeName => _pipeName;

    public void Start()
    {
        if (_loop is not null)
        {
            return;
        }

        _loop = Task.Run(() => AcceptLoopAsync(_disposeCts.Token));
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
        await AcceptLoopAsync(linked.Token).ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = CreatePipe();
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                server?.Dispose();
                break;
            }
            catch (Exception)
            {
                server?.Dispose();
                try
                {
                    await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }

            _ = Task.Run(() => HandleClientAsync(server, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream server, CancellationToken serverToken)
    {
        try
        {
            using (server)
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(serverToken))
            {
                timeout.CancelAfter(RequestTimeout);
                using var reader = new StreamReader(server, new UTF8Encoding(false), false, 8192, leaveOpen: true);
                using var writer = new StreamWriter(server, new UTF8Encoding(false), 8192, leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                IpcResponse response = IpcResponse.Fail("Некорректный формат запроса.");
                if (string.IsNullOrWhiteSpace(line))
                {
                    response = IpcResponse.Fail("Пустой запрос.");
                }
                else
                {
                    IpcRequest? request = null;
                    var parsed = true;
                    try
                    {
                        request = JsonSerializer.Deserialize<IpcRequest>(line, IpcJson.Options);
                    }
                    catch (JsonException ex)
                    {
                        parsed = false;
                        response = IpcResponse.Fail("Некорректный JSON запроса: " + ex.Message);
                    }

                    if (!parsed)
                    {
                        // response already set by catch
                    }
                    else if (request is null)
                    {
                        response = IpcResponse.Fail("Некорректный формат запроса.");
                    }
                    else
                    {
                        try
                        {
                            response = await _handler(request, timeout.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!serverToken.IsCancellationRequested)
                        {
                            response = IpcResponse.Fail("Операция не завершилась вовремя.");
                        }
                        catch (Exception ex)
                        {
                            response = IpcResponse.Fail("Ошибка обработки команды: " + ex.Message);
                        }
                    }
                }

                var json = JsonSerializer.Serialize(response, IpcJson.Options);
                await writer.WriteLineAsync(json.AsMemory(), timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Client disconnected or server is stopping; next connection will be accepted by the loop.
        }
    }

    private NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize,
            AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            0,
            0,
            security);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _disposeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        if (_loop is not null)
        {
            try
            {
                await Task.WhenAny(_loop, Task.Delay(1500)).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }

        _disposeCts.Dispose();
    }
}

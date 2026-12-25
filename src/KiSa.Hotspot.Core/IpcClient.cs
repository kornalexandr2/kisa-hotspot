using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KiSa.Hotspot.Core;

public sealed class IpcClient
{
    private readonly string _pipeName;
    private readonly string _serverName;

    public IpcClient(string? pipeName = null, string? serverName = null)
    {
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? IpcConstants.DefaultPipeName : pipeName;
        _serverName = string.IsNullOrWhiteSpace(serverName) ? "." : serverName;
    }

    public async Task<IpcResponse> SendAsync(
        IpcRequest request,
        int connectTimeoutMs = 1000,
        int requestTimeoutMs = 30000,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            using var pipe = new NamedPipeClientStream(_serverName, _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectTimeout.CancelAfter(Math.Max(100, connectTimeoutMs));
            try
            {
                await pipe.ConnectAsync(connectTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return IpcResponse.Fail("Служба KiSa Hotspot не запущена или не отвечает.");
            }
            catch (TimeoutException)
            {
                return IpcResponse.Fail("Служба KiSa Hotspot не запущена или не отвечает.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return IpcResponse.Fail("Не удалось подключиться к службе KiSa Hotspot: " + ex.Message);
            }

            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            requestTimeout.CancelAfter(Math.Max(1000, requestTimeoutMs));
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 8192, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 8192, leaveOpen: true);
            try
            {
                var json = JsonSerializer.Serialize(request, IpcJson.Options);
                await writer.WriteLineAsync(json.AsMemory(), requestTimeout.Token).ConfigureAwait(false);
                var line = await reader.ReadLineAsync(requestTimeout.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(line))
                {
                    return IpcResponse.Fail("Служба закрыла соединение без ответа.");
                }

                return JsonSerializer.Deserialize<IpcResponse>(line, IpcJson.Options)
                    ?? IpcResponse.Fail("Пустой ответ службы.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return IpcResponse.Fail("Служба не ответила вовремя.");
            }
            catch (IOException ex)
            {
                return IpcResponse.Fail("Ошибка обмена со службой: " + ex.Message);
            }
            catch (JsonException ex)
            {
                return IpcResponse.Fail("Некорректный ответ службы: " + ex.Message);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return IpcResponse.Fail("Ошибка обращения к службе: " + ex.Message);
        }
    }
}

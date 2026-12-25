using KiSa.Hotspot.Core;
using Microsoft.Extensions.Hosting;

namespace KiSa.Hotspot.Service;

public sealed class HotspotWorker : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Directory.CreateDirectory(AppPaths.LogsDirectory);
        using var log = new AppLog();
        log.Info("SERVICE_HOST_START");
        HotspotServiceRuntime? runtime = null;
        IpcServer? server = null;
        try
        {
            runtime = new HotspotServiceRuntime(new SettingsStore(), log);
            server = new IpcServer(IpcConstants.DefaultPipeName, runtime.HandleAsync);
            server.Start();
            var status = await runtime.StartServiceAsync(autoStartEngine: true, stoppingToken).ConfigureAwait(false);
            log.Info($"SERVICE_AUTOSTART_RESULT state={status.State} message={status.Message}");
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            log.Error("SERVICE_FATAL " + ex);
            throw;
        }
        finally
        {
            if (server is not null)
            {
                await server.DisposeAsync().ConfigureAwait(false);
            }

            if (runtime is not null)
            {
                await runtime.DisposeAsync().ConfigureAwait(false);
            }

            log.Info("SERVICE_HOST_STOP");
        }
    }
}

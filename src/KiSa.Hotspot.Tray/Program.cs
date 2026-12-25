namespace KiSa.Hotspot.Tray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\KiSaHotspotTray.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            try
            {
                using var showEvent = EventWaitHandle.OpenExisting(@"Local\KiSaHotspotTray.Show");
                showEvent.Set();
            }
            catch (Exception)
            {
            }

            return;
        }

        using var showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\KiSaHotspotTray.Show");
        ApplicationConfiguration.Initialize();
        var startMinimized = args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        using var form = new MainForm(startMinimized);
        var registration = ThreadPool.RegisterWaitForSingleObject(
            showRequest,
            (_, _) =>
            {
                try
                {
                    if (!form.IsDisposed)
                    {
                        form.BeginInvoke(new Action(form.ShowFromTray));
                    }
                }
                catch (Exception)
                {
                }
            },
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
        Application.Run(form);
        registration.Unregister(null);
    }
}

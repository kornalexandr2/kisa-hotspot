using System;
using System.Runtime.InteropServices;

namespace KiSa.Hotspot.Core;

public static class WinpkFilterInfo
{
    public const string ProductName = "Windows Packet Filter (WinpkFilter)";
    public const string VendorName = "NT Kernel Resources";
    public const string ProductUrl = "https://www.ntkernel.com/windows-packet-filter/";
    public const string LicensingUrl = "https://ntkernel.com/windows-packet-filter/licensing";
}

public sealed class WinpkFilterDriverChecker : IDriverChecker
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceRunning = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr serviceControlManager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr service, out ServiceStatus serviceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    public DriverStatus Check()
    {
        IntPtr scm = IntPtr.Zero;
        IntPtr service = IntPtr.Zero;
        try
        {
            scm = OpenSCManager(null, null, ScManagerConnect);
            if (scm == IntPtr.Zero)
            {
                return new DriverStatus(false, false, "Не удалось открыть диспетчер служб Windows (код " + Marshal.GetLastWin32Error() + ").");
            }

            service = OpenService(scm, "ndisrd", ServiceQueryStatus);
            if (service == IntPtr.Zero)
            {
                return new DriverStatus(false, false,
                    "Драйвер WinpkFilter (ndisrd) не установлен. Установите Windows Packet Filter с официального сайта NT Kernel и повторите запуск.");
            }

            if (!QueryServiceStatus(service, out var status))
            {
                return new DriverStatus(true, false, "Не удалось получить состояние драйвера ndisrd (код " + Marshal.GetLastWin32Error() + ").");
            }

            var running = status.CurrentState == ServiceRunning;
            return new DriverStatus(true, running,
                running ? "Драйвер WinpkFilter (ndisrd) установлен и работает." : "Драйвер WinpkFilter (ndisrd) установлен, но не запущен.");
        }
        catch (Exception ex)
        {
            return new DriverStatus(false, false, "Ошибка проверки драйвера WinpkFilter: " + ex.Message);
        }
        finally
        {
            if (service != IntPtr.Zero)
            {
                CloseServiceHandle(service);
            }

            if (scm != IntPtr.Zero)
            {
                CloseServiceHandle(scm);
            }
        }
    }
}

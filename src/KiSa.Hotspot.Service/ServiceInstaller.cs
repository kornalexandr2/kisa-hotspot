using System.Diagnostics;
using System.Security.Principal;

namespace KiSa.Hotspot.Service;

public static class ServiceInstaller
{
    public const string ServiceName = "KiSaHotspotService";
    public const string DisplayName = "KiSa Hotspot Service";
    private const string Description = "Управляет хотспотом KiSa Hotspot (WinpkFilter NAT).";

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool IsInstalled()
    {
        try
        {
            var startInfo = new ProcessStartInfo("sc.exe")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add("query");
            startInfo.ArgumentList.Add(ServiceName);
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static int Install(bool start)
    {
        if (!IsAdministrator())
        {
            Console.Error.WriteLine("Установка службы требует прав администратора. Запустите команду из консоли с повышением прав (UAC).");
            return 5;
        }

        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
        {
            Console.Error.WriteLine("Не удалось определить путь к исполняемому файлу службы.");
            return 5;
        }

        var binPath = $"\"{exe}\" --service";
        var code = RunSc("create", ServiceName, "binPath=", binPath, "start=", "auto", "DisplayName=", DisplayName);
        if (code != 0)
        {
            return code;
        }

        RunSc("description", ServiceName, Description);
        RunSc("failure", ServiceName, "reset=", "86400", "actions=", "restart/5000/restart/10000/restart/30000");
        if (start)
        {
            code = RunSc("start", ServiceName);
            if (code != 0)
            {
                return code;
            }
        }

        Console.WriteLine($"Служба «{ServiceName}» установлена.");
        return 0;
    }

    public static int Uninstall()
    {
        if (!IsAdministrator())
        {
            Console.Error.WriteLine("Удаление службы требует прав администратора. Запустите команду из консоли с повышением прав (UAC).");
            return 5;
        }

        RunSc("stop", ServiceName);
        var code = RunSc("delete", ServiceName);
        if (code == 0)
        {
            Console.WriteLine($"Служба «{ServiceName}» удалена.");
        }

        return code;
    }

    private static int RunSc(params string[] arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo("sc.exe")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                Console.Error.WriteLine("Не удалось запустить sc.exe.");
                return 5;
            }

            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (!string.IsNullOrWhiteSpace(stdout))
            {
                Console.WriteLine(stdout.TrimEnd());
            }

            if (!string.IsNullOrWhiteSpace(stderr))
            {
                Console.Error.WriteLine(stderr.TrimEnd());
            }

            return process.ExitCode;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Ошибка вызова sc.exe: " + ex.Message);
            return 5;
        }
    }
}

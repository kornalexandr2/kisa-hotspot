using System;
using System.IO;

namespace KiSa.Hotspot.Core;

public static class AppPaths
{
    public static string Root
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("KISA_HOTSPOT_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(custom))
            {
                return custom;
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "KiSaHotspot");
        }
    }

    public static string SettingsFile => Path.Combine(Root, "settings.json");

    public static string LogsDirectory => Path.Combine(Root, "logs");

    public static string LeasesFile => Path.Combine(Root, "leases.json");

    public static string RuntimeStateFile => Path.Combine(Root, "runtime-state.json");
}

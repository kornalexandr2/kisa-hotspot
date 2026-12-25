using System;
using System.Linq;

namespace KiSa.Hotspot.Core;

/// <summary>
/// Single source of truth for whether WinpkFilter NAT correction is required.
/// With one IPv4 address on the upstream adapter ICS already translates clients through it,
/// so neither correction nor the third-party driver is needed.
/// </summary>
public static class WinpkFilterRequirement
{
    public static bool IsCorrectionNeeded(UpstreamInfo upstream)
    {
        ArgumentNullException.ThrowIfNull(upstream);
        return upstream.SelectedIp is not null
            && upstream.Candidates.Any(c => !string.Equals(c.IpAddress, upstream.SelectedIp, StringComparison.Ordinal));
    }

    public static string DescribeDriver(UpstreamInfo upstream, DriverStatus driver)
    {
        ArgumentNullException.ThrowIfNull(upstream);
        ArgumentNullException.ThrowIfNull(driver);
        if (!IsCorrectionNeeded(upstream))
        {
            return upstream.Candidates.Count == 1
                ? "WinpkFilter: не требуется (один IPv4)"
                : "WinpkFilter: не требуется";
        }

        if (driver.Running)
        {
            return "WinpkFilter: работает";
        }

        return driver.Installed
            ? "WinpkFilter: установлен, не запущен"
            : "WinpkFilter: не установлен";
    }
}

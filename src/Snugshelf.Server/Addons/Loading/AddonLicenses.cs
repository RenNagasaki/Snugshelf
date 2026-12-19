namespace Snugshelf.Server.Addons.Loading;

/// <summary>The AGPL-3.0-compatible licenses an addon may carry (ADDONS.md 8), as SPDX ids.</summary>
public static class AddonLicenses
{
    public static IReadOnlySet<string> Allowed { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "AGPL-3.0-only",
        "AGPL-3.0-or-later",
        "GPL-3.0-only",
        "GPL-3.0-or-later",
        "LGPL-3.0-only",
        "LGPL-3.0-or-later",
        "LGPL-2.1-or-later",
        "MIT",
        "Apache-2.0",
        "BSD-2-Clause",
        "BSD-3-Clause",
        "MPL-2.0",
        "ISC",
        "Zlib",
    };

    public static bool IsAllowed(string? license) => license is not null && Allowed.Contains(license);
}

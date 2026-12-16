using System.Reflection;

namespace Snugshelf.Server.Api;

/// <summary>Antwort von <c>GET /api/v1/system/info</c> (ARCHITECTURE §7). Ohne Anmeldung abrufbar, Apps prüfen damit die Kompatibilität.</summary>
/// <param name="Version">Server-Version (SemVer, aus dem Git-Tag).</param>
/// <param name="MinClientVersion">Älteste App-Version, die mit diesem Server arbeitet.</param>
/// <param name="License">SPDX-Kennung der Lizenz.</param>
/// <param name="SourceUrl">Quellcode dieser Version (AGPL §13).</param>
/// <param name="SetupRequired">Es gibt noch keinen Admin, <c>POST /setup</c> ist mit dem Setup-Token offen (D18).</param>
/// <summary><c>GET /system/info</c>. <see cref="StallSeconds"/>: Stillstands-Wächter der Player (<c>Playback:StallSeconds</c>, D81).</summary>
/// <param name="ViewFormats">View format majors the server serves (VIEWS.md 7.1); a client registers its catalogue again when they change.</param>
public sealed record SystemInfoResponse(
    string Version, string MinClientVersion, string License, string SourceUrl, bool SetupRequired, int StallSeconds = 10, IReadOnlyList<int>? ViewFormats = null);

public interface ISystemInfo
{
    SystemInfoResponse Get();
}

/// <summary>Liest Version und Quell-Link aus den Assembly-Attributen (gesetzt per MSBuild, DEPLOYMENT).</summary>
public sealed class SystemInfo : ISystemInfo
{
    /// <summary>Wird angehoben, wenn eine API-Änderung ältere Apps ausschließt (§7).</summary>
    public const string MinClientVersion = "0.1.0";

    public const string License = "AGPL-3.0-only";

    private readonly SystemInfoResponse _info;

    public SystemInfo()
    {
        var assembly = typeof(SystemInfo).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        // SemVer-Build-Metadaten („+<sha>“) gehören nicht zur Version, die Apps vergleichen.
        var version = informational.Split('+', 2)[0];
        var sourceUrl = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "SourceUrl")?.Value ?? string.Empty;
        _info = new SystemInfoResponse(version, MinClientVersion, License, sourceUrl, SetupRequired: false);
    }

    public SystemInfoResponse Get() => _info;
}

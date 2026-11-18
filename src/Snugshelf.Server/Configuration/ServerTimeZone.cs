namespace Snugshelf.Server.Configuration;

/// <summary>Zeitzone der Zeitpläne (ARCHITECTURE §9): <c>Server:TimeZone</c>, sonst <c>TZ</c>, sonst UTC. Nur IANA-Namen.</summary>
public static class ServerTimeZone
{
    public static TimeZoneInfo? Resolve(string? configured, string? tzEnvironment, ICollection<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (!string.IsNullOrWhiteSpace(configured))
            return Find(configured.Trim(), "Server:TimeZone", errors);

        // TZ darf laut POSIX mit ':' beginnen (":Europe/Berlin").
        var tz = tzEnvironment?.Trim().TrimStart(':');
        return string.IsNullOrEmpty(tz) ? TimeZoneInfo.Utc : Find(tz, "TZ", errors);
    }

    private static TimeZoneInfo? Find(string id, string source, ICollection<string> errors)
    {
        if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) && (zone.HasIanaId || id == "UTC"))
            return zone;
        errors.Add($"{source}: unknown IANA time zone '{id}' (e.g. 'Europe/Berlin' or 'UTC').");
        return null;
    }
}

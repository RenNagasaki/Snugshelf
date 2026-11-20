using Cronos;

namespace Snugshelf.Scanning.Triggers;

/// <summary>
/// <c>Library.ScanSchedule</c>: Cron mit fünf Feldern in <c>Server:TimeZone</c>, wie die Timer des Hosts (Cronos löst die
/// Zeitumstellung gleich auf). Geprüft wird der Ausdruck schon beim Speichern der Bibliothek.
/// </summary>
public static class ScanSchedule
{
    /// <summary>Liegt ein Zeitpunkt des Plans in (<paramref name="after"/>, <paramref name="until"/>]? Ungültig oder leer = nie.</summary>
    public static bool IsDue(string? expression, TimeZoneInfo zone, DateTimeOffset after, DateTimeOffset until)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (string.IsNullOrWhiteSpace(expression) || until <= after)
            return false;
        CronExpression cron;
        try
        {
            cron = CronExpression.Parse(expression.Trim(), CronFormat.Standard);
        }
        catch (CronFormatException)
        {
            return false;
        }
        return cron.GetNextOccurrence(after, zone) is { } next && next <= until;
    }

    /// <summary>Zeitzone der Zeitpläne (ARCHITECTURE §9): <c>Server:TimeZone</c>, sonst <c>TZ</c>, sonst UTC. Unbekannte Namen prüft schon der Start.</summary>
    public static TimeZoneInfo Zone(string? configured)
    {
        foreach (var candidate in new[] { configured, Environment.GetEnvironmentVariable("TZ") })
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(candidate.Trim());
            }
            catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                return TimeZoneInfo.Utc;
            }
        }
        return TimeZoneInfo.Utc;
    }
}

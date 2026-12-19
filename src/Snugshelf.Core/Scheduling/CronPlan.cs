using System.Diagnostics.CodeAnalysis;
using Cronos;

namespace Snugshelf.Core.Scheduling;

/// <summary>
/// Cron-Auswertung für alle Zeitpläne (ARCHITECTURE §9 „Zeitzone“, Review Restplan M-9, M3.5 H-5): Timer des Hosts,
/// <c>Jobs:NightlyCron</c>, <c>Library.ScanSchedule</c>, <c>ImportSource.Schedule</c>. Zeitpläne, die ein Admin eingibt,
/// haben fünf Felder, nur Timer des Hosts dürfen Sekunden vorn tragen (<paramref name="allowSeconds"/>). Cronos löst die
/// Zeitumstellung auf: Eine Zeit in der doppelten Stunde (Winterzeit) kommt genau einmal, eine in der fehlenden Stunde
/// (Sommerzeit) direkt nach der Umstellung.
/// </summary>
public sealed class CronPlan
{
    private readonly CronExpression _expression;

    private CronPlan(CronExpression expression, string text)
    {
        _expression = expression;
        Text = text;
    }

    public string Text { get; }

    /// <summary>Wirft <see cref="FormatException"/> bei einem ungültigen Ausdruck.</summary>
    public static CronPlan Parse(string expression, bool allowSeconds = false)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return TryParse(expression, out var plan, out var error, allowSeconds) ? plan : throw new FormatException(error);
    }

    /// <summary>Prüft beim Speichern (400 mit eigenem Code des Aufrufers). Leer oder nur Leerzeichen ist ungültig.</summary>
    public static bool TryParse(string? expression, [NotNullWhen(true)] out CronPlan? plan, [NotNullWhen(false)] out string? error, bool allowSeconds = false)
    {
        plan = null;
        error = null;
        var text = expression?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            error = "The cron expression is empty.";
            return false;
        }
        var fields = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        var format = allowSeconds && fields == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard;
        try
        {
            plan = new CronPlan(CronExpression.Parse(text, format), text);
            return true;
        }
        catch (CronFormatException e)
        {
            error = $"'{text}' is not a cron expression with {(allowSeconds ? "five or six" : "five")} fields ({e.Message}).";
            return false;
        }
    }

    /// <summary>Nächster Zeitpunkt echt nach <paramref name="after"/>, in UTC. <c>null</c>, wenn keiner mehr kommt.</summary>
    public DateTimeOffset? Next(DateTimeOffset after, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return _expression.GetNextOccurrence(after, zone)?.ToUniversalTime();
    }

    /// <summary>Liegt ein Zeitpunkt des Plans in (<paramref name="after"/>, <paramref name="until"/>]?</summary>
    public bool IsDue(TimeZoneInfo zone, DateTimeOffset after, DateTimeOffset until) =>
        until > after && Next(after, zone) is { } next && next <= until;

    /// <summary>Wie <see cref="IsDue(TimeZoneInfo, DateTimeOffset, DateTimeOffset)"/> für einen gespeicherten Ausdruck. Leer oder ungültig = nie.</summary>
    public static bool IsDue(string? expression, TimeZoneInfo zone, DateTimeOffset after, DateTimeOffset until)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return !string.IsNullOrWhiteSpace(expression) && TryParse(expression, out var plan, out _) && plan.IsDue(zone, after, until);
    }

    /// <summary>
    /// Zeitzone der Zeitpläne: <c>Server:TimeZone</c>, sonst <c>TZ</c> (darf laut POSIX mit <c>:</c> beginnen), sonst UTC.
    /// Nur IANA-Namen (und <c>UTC</c>). Ein unbekannter Name landet in <paramref name="errors"/> (der Start bricht ab).
    /// </summary>
    public static TimeZoneInfo? ResolveZone(string? configured, string? tzEnvironment, ICollection<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (!string.IsNullOrWhiteSpace(configured))
            return Find(configured.Trim(), "Server:TimeZone", errors);
        var tz = tzEnvironment?.Trim().TrimStart(':');
        return string.IsNullOrEmpty(tz) ? TimeZoneInfo.Utc : Find(tz, "TZ", errors);
    }

    /// <summary>
    /// Zeitzone für Module, die nur <c>Server:TimeZone</c> kennen (<c>TZ</c> aus der Umgebung). Unbekannte Namen prüft
    /// schon der Start, hier fällt ein solcher Name auf UTC zurück.
    /// </summary>
    public static TimeZoneInfo Zone(string? configured) =>
        ResolveZone(configured, Environment.GetEnvironmentVariable("TZ"), new List<string>()) ?? TimeZoneInfo.Utc;

    private static TimeZoneInfo? Find(string id, string source, ICollection<string> errors)
    {
        if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) && (zone.HasIanaId || id == "UTC"))
            return zone;
        errors.Add($"{source}: unknown IANA time zone '{id}' (e.g. 'Europe/Berlin' or 'UTC').");
        return null;
    }

    public override string ToString() => Text;
}

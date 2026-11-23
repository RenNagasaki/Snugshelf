using Cronos;

namespace Snugshelf.Server.Timers;

/// <summary>
/// Cron-Ausdruck mit fünf Feldern in <c>Server:TimeZone</c> (ARCHITECTURE §9 „Zeitzone“). Cronos löst die Zeitumstellung
/// auf: Eine Zeit in der doppelten Stunde (Winterzeit) kommt genau einmal, eine in der fehlenden Stunde (Sommerzeit)
/// direkt nach der Umstellung.
/// </summary>
public sealed class CronSchedule
{
    private readonly CronExpression _expression;

    private CronSchedule(CronExpression expression, TimeZoneInfo zone, string text)
    {
        _expression = expression;
        Zone = zone;
        Text = text;
    }

    public TimeZoneInfo Zone { get; }

    public string Text { get; }

    /// <summary>Wirft <see cref="CronFormatException"/> bei einem ungültigen Ausdruck.</summary>
    public static CronSchedule Parse(string expression, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(zone);
        // Fünf Felder, oder sechs mit Sekunden vorn (Timer unter einer Minute, z. B. progress-flush).
        var format = expression.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard;
        return new CronSchedule(CronExpression.Parse(expression, format), zone, expression);
    }

    /// <summary>Nächster Zeitpunkt echt nach <paramref name="after"/>, in UTC. <c>null</c>, wenn keiner mehr kommt.</summary>
    public DateTimeOffset? Next(DateTimeOffset after) => _expression.GetNextOccurrence(after, Zone)?.ToUniversalTime();

    public override string ToString() => $"{Text} ({Zone.Id})";
}

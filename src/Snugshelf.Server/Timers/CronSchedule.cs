using Snugshelf.Core.Scheduling;

namespace Snugshelf.Server.Timers;

/// <summary>
/// Zeitplan eines Timers des Hosts in <c>Server:TimeZone</c> (ARCHITECTURE §9 „Zeitzone“): <see cref="CronPlan"/> mit fünf
/// Feldern oder sechs mit Sekunden vorn (Timer unter einer Minute, z. B. <c>progress-flush</c>), samt Zeitzone.
/// </summary>
public sealed class CronSchedule
{
    private readonly CronPlan _plan;

    private CronSchedule(CronPlan plan, TimeZoneInfo zone)
    {
        _plan = plan;
        Zone = zone;
    }

    public TimeZoneInfo Zone { get; }

    public string Text => _plan.Text;

    /// <summary>Wirft <see cref="FormatException"/> bei einem ungültigen Ausdruck.</summary>
    public static CronSchedule Parse(string expression, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(zone);
        return new CronSchedule(CronPlan.Parse(expression, allowSeconds: true), zone);
    }

    /// <summary>Nächster Zeitpunkt echt nach <paramref name="after"/>, in UTC. <c>null</c>, wenn keiner mehr kommt.</summary>
    public DateTimeOffset? Next(DateTimeOffset after) => _plan.Next(after, Zone);

    public override string ToString() => $"{Text} ({Zone.Id})";
}

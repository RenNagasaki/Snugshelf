namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// The time limits of an addon's request backend and media manager, by who waits: a job or an approval
/// (<see cref="Service"/>), a scan (<see cref="DateAdded"/>), an open page (<see cref="Page"/>), the caller of a webhook
/// (<see cref="Webhook"/>). Synchronous members have none.
/// </summary>
internal static class ServiceCallLimits
{
    /// <summary>
    /// Snapshot load, resolve, monitored states, entry files, delete, action, entry removal; send, entry states, queue,
    /// holdings.
    /// </summary>
    public static readonly TimeSpan Service = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan DateAdded = TimeSpan.FromMinutes(15);

    /// <summary>Library coverage and the advanced options of a request.</summary>
    public static readonly TimeSpan Page = TimeSpan.FromSeconds(15);

    public static readonly TimeSpan Webhook = TimeSpan.FromSeconds(10);
}

using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Data;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// Decision 14 at every start, right after the service registries froze: the <c>Points</c> of every service row of an
/// addon loaded at this start, or of a built-in's addon id, become the points that addon registers for the row's kind (a
/// kind no longer registered gets none and stops blocking). Rows of a disabled or missing addon keep their stored points.
/// </summary>
public sealed partial class ServicePointReconciliation(
    IDbContextFactory<SnugshelfDbContext> contexts,
    AddonRegistry addons,
    IRequestBackendRegistry backends,
    IMediaManagerRegistry managers,
    ILogger<ServicePointReconciliation> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var present = addons.Addons.Select(a => a.Id)
            .Concat(backends.All.Concat(managers.All).Where(i => i.BuiltIn).Select(i => i.AddonId))
            .Distinct(StringComparer.Ordinal).ToList();
        if (present.Count == 0)
            return;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.ExternalServices.Where(s => present.Contains(s.AddonId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var changed = 0;
        foreach (var row in rows)
        {
            var registered = ServicePoints.Format(
                (backends.Find(row.AddonId, row.Kind) ?? managers.Find(row.AddonId, row.Kind))?.Points ?? []);
            if (ServicePoints.Parse(row.Points).SetEquals(ServicePoints.Parse(registered)))
                continue;
            LogReconciled(logger, row.Id, row.AddonId, row.Kind, row.Points, registered);
            row.Points = registered;
            changed++;
        }
        if (changed > 0)
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Service {ServiceId} ({AddonId}, kind {Kind}): points '{Old}' reconciled to '{New}'")]
    private static partial void LogReconciled(ILogger logger, Guid serviceId, string addonId, string kind, string old, string @new);
}

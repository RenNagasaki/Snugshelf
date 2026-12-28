using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;

namespace Snugshelf.Server.Addons.Hosting;

public sealed class AddonJobScheduler(AddonContext context, AddonContributions contributions, IJobScheduler scheduler,
    IDbContextFactory<SnugshelfDbContext> contexts) : IAddonJobScheduler
{
    public async Task<Guid> EnqueueAsync(string name, JsonObject? parameters = null, CancellationToken cancellationToken = default)
    {
        AddonTransactionScope.ThrowIfActive();
        var request = new JobRequest(Kind(name), Parameters: parameters?.ToJsonString() ?? "{}");
        return (await scheduler.EnqueueAsync(request, cancellationToken).ConfigureAwait(false)).JobId;
    }

    public async Task<Guid?> EnqueueIfIdleAsync(string name, CancellationToken cancellationToken = default)
    {
        AddonTransactionScope.ThrowIfActive();
        var kind = Kind(name);
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await db.Jobs.AnyAsync(j => j.Kind == kind && (j.State == JobState.Queued || j.State == JobState.Running), cancellationToken).ConfigureAwait(false))
                return null;
        }
        return await EnqueueAsync(name, null, cancellationToken).ConfigureAwait(false);
    }

    private string Kind(string name) => contributions.Jobs.Any(j => j.Name == name)
        ? context.Id + ":" + name
        : throw new ArgumentException($"Job '{name}' is not registered by addon {context.Id}.", nameof(name));
}

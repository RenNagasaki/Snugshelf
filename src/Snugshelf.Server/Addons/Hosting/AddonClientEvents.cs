using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Core.Events;
using Snugshelf.Data;

namespace Snugshelf.Server.Addons.Hosting;

public sealed class AddonClientEvents(AddonContext context, AddonContributions contributions, IEventBus bus,
    IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, IDbContextFactory<SnugshelfDbContext> contexts) : IAddonClientEvents
{
    public void Publish(string name, object payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (!contributions.ClientEvents.Any(e => e.Name == name))
            throw new ArgumentException($"Client event '{name}' is not registered by addon {context.Id}.", nameof(name));
        var element = JsonSerializer.SerializeToElement(payload, payload.GetType(), json.Value.SerializerOptions);
        bus.Publish(new AddonClientEvent(context.Id + ":" + name, element));
    }

    public async Task PublishLibraryChangedAsync(Guid libraryId, Guid userId, CancellationToken cancellationToken = default)
    {
        string? type;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            type = await db.Libraries.Where(l => l.Id == libraryId).Select(l => l.Type).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }
        if (type is null)
            return;
        if (!contributions.LibraryTypes.Any(t => t.Name == type))
            throw new ArgumentException($"Library {libraryId} has the type '{type}', which addon {context.Id} did not register.", nameof(libraryId));
        bus.Publish(new LibraryChangedEvent(libraryId, userId));
    }
}

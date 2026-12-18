using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Catalogue;
using Snugshelf.Data.Export;
using Snugshelf.Data.Users;

namespace Snugshelf.Data.Requests;

/// <summary>Data layer of the requests (D146), called from the host.</summary>
public static class RequestDataServices
{
    public static IServiceCollection AddSnugshelfRequestData(this IServiceCollection services)
    {
        services.AddSingleton<IUserExportPart, RequestExportPart>();
        return services;
    }
}

/// <summary>
/// Deleting a user deletes their requests and keeps the requests they decided, without the decider. The *arr entries and
/// any user tag there stay (REQUESTS "User deletion").
/// </summary>
internal sealed class RequestUserDeletionStep : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = ["MediaRequest"];

    public int Order => 40;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        await db.MediaRequests.Where(r => r.UserId == context.UserId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.MediaRequests.Where(r => r.DecidedByUserId == context.UserId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.DecidedByUserId, (Guid?)null), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Data export <c>requests</c> (D101), only with <c>scope=full</c>: the user's requests without *arr internals.</summary>
public sealed class RequestExportPart : IUserExportPart
{
    public string Key => "requests";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var requests = await db.MediaRequests.AsNoTracking().Where(r => r.UserId == userId).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var result = new JsonArray();
        foreach (var request in requests)
        {
            var seasons = request.Seasons is null ? null : new JsonArray(request.Seasons.Select(s => (JsonNode)s).ToArray());
            result.Add(new JsonObject
            {
                ["title"] = request.Title,
                ["kind"] = request.Kind.ToString().ToLowerInvariant(),
                ["catalogueId"] = CatalogueId.FromStored(request.CatalogueProvider, request.CatalogueKey).ToString(),
                ["quality"] = request.Is4K ? "4k" : "standard",
                ["seasons"] = seasons,
                ["status"] = request.Status.ToString().ToLowerInvariant(),
                ["createdAt"] = request.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
                ["decidedAt"] = request.DecidedAt?.ToString("O", CultureInfo.InvariantCulture),
            });
        }
        return result;
    }
}

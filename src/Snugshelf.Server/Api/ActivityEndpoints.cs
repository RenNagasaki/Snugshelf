using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>GET /activity</c>: aktive Sessions für die Admin-Seite „Aktivität“ über <see cref="IActiveSessions"/> (D81, M-6), mit
/// Namen von User, Device und Item aus einer Abfrage je Liste und dem Encoder laufender Transcodes (Welle 0b, B-8).
/// </summary>
public static class ActivityEndpoints
{
    public static RouteGroupBuilder MapActivityEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/activity", ListAsync)
            .WithTags("Admin")
            .WithName("listActivity")
            .WithSummary("Active playback sessions with user, device and item names, mode, reasons, encoder and position, without client addresses.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<ActivityView>>, ProblemHttpResult>> ListAsync(
        ClaimsPrincipal principal, IActiveSessions sessions, ITranscodeManager transcodes, IItemKinds kinds,
        IDbContextFactory<SnugshelfDbContext> contexts, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(principal) is not { } adminId)
            return ApiProblem.NotSignedIn();
        var active = sessions.Snapshot().Where(s => s.State == SessionState.Active).ToList();
        if (active.Count == 0)
            return TypedResults.Ok<IReadOnlyList<ActivityView>>([]);

        var userIds = active.Select(s => s.UserId).Distinct().ToList();
        var deviceIds = active.Select(s => s.DeviceId).Distinct().ToList();
        var itemIds = active.Select(s => s.ItemId).Distinct().ToList();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);
        var devices = await db.Devices.AsNoTracking().Where(d => deviceIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);
        var visible = db.VisibleItemsFor(ItemViewer.Admin(adminId));
        var items = await visible.Where(i => itemIds.Contains(i.Id))
            .Select(ActivityItem.Projection).ToDictionaryAsync(i => i.Id, cancellationToken);
        // Series entries get group and series (M3 Welle 0d, Review M-3, roles of D165), one query each.
        bool IsEntry(ActivityItem? item) => item is not null && kinds.RoleOf(item.Kind) == ItemKindRole.SeriesEntry;
        var seasonIds = items.Values.Where(i => IsEntry(i) && i.ParentId is not null).Select(i => i.ParentId!.Value).Distinct().ToList();
        var seasons = await visible.Where(i => seasonIds.Contains(i.Id))
            .Select(ActivityItem.Projection).ToDictionaryAsync(i => i.Id, cancellationToken);
        var showIds = seasons.Values.Where(i => i.ParentId is not null).Select(i => i.ParentId!.Value).Distinct().ToList();
        var shows = await visible.Where(i => showIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Title, cancellationToken);
        return TypedResults.Ok<IReadOnlyList<ActivityView>>([.. active.Select(s =>
        {
            var item = items.GetValueOrDefault(s.ItemId);
            var season = IsEntry(item) && item!.ParentId is { } parent ? seasons.GetValueOrDefault(parent) : null;
            var show = season?.ParentId is { } showId ? shows.GetValueOrDefault(showId) : null;
            return ActivityView.From(s, users.GetValueOrDefault(s.UserId, ""), devices.GetValueOrDefault(s.DeviceId, ""), item?.Title ?? "",
                transcodes.EncoderOf(s.SessionId)) with
            {
                ShowTitle = show, SeasonNumber = season?.IndexNumber, EpisodeNumber = IsEntry(item) ? item!.IndexNumber : null,
            };
        })]);
    }
}

internal sealed record ActivityItem(Guid Id, string Title, ItemKind Kind, Guid? ParentId, int? IndexNumber)
{
    public static readonly System.Linq.Expressions.Expression<Func<Item, ActivityItem>> Projection =
        i => new ActivityItem(i.Id, i.Title, i.Kind, i.ParentId, i.IndexNumber);
}

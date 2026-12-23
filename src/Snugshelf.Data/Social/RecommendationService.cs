using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Avatars;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Users;
using Snugshelf.Data.Items;

namespace Snugshelf.Data.Social;

/// <summary>
/// The title of a recommendation: kind, catalogue id, display title and age rating stage. <see cref="OnShelf"/> = recommended
/// from a library item, so a recipient must see a library item of that title; a Discover title only needs the age rating.
/// </summary>
public sealed record RecommendationTarget(DiscoverKind Kind, CatalogueId CatalogueId, string Title, int? AgeRating, bool OnShelf);

/// <summary>A possible recipient; <see cref="AlreadyRecommended"/> = the caller's earlier recommendation of this title is still open.</summary>
public sealed record RecommendationRecipientView(UserBrief User, bool AlreadyRecommended);

/// <summary>Outcome per recipient: <see cref="Code"/> <c>null</c> = sent (with <see cref="RecommendationId"/>), else the refusal.</summary>
public sealed record RecommendationSendResult(Guid UserId, string? Code, Guid? RecommendationId);

/// <summary>Answer of <c>POST /recommendations</c>, one result per distinct recipient in request order.</summary>
public sealed record RecommendationSendView(IReadOnlyList<RecommendationSendResult> Results);

/// <summary>An open recommendation to the caller; <see cref="ItemId"/> = the library item the caller sees for it, else a Discover title.</summary>
public sealed record RecommendationEntry(Guid Id, UserBrief From, string? Note, DateTimeOffset CreatedAt, DiscoverKind Kind, CatalogueId CatalogueId, Guid? ItemId);

/// <summary>Payload keys of <c>recommendation</c> notifications.</summary>
public static class RecommendationPayloadKeys
{
    public const string RecommendationId = "recommendationId";
    public const string FromUserId = "fromUserId";
    public const string FromName = "fromName";
    public const string Title = "title";
}

/// <summary>
/// Recommendations (D155 (g)): a user recommends a movie or show to users who can see it, with an optional note; at
/// most one open recommendation per sender, recipient and title (filtered unique index). Read per recipient: only titles
/// the recipient can still see, as the visible library item when there is one, else as the Discover title. Rows from a
/// sender the recipient blocked are stored but hidden and notify nobody (<see cref="SocialBlocks"/>); a recipient can
/// report a note to the admins.
/// </summary>
public sealed class RecommendationService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IItemVisibilityCache visibility,
    INotificationPublisher notifications,
    IUserAvatarUrls avatars,
    IAdminNotices notices,
    IItemKinds kinds,
    ICatalogueProviderRegistry catalogue,
    TimeProvider time)
{
    public const int MaxRecipients = 50;

    public const int MaxListed = 100;

    private const int MaxPayloadTitle = 300;

    /// <summary>Open rows read per list; titles the viewer no longer sees are skipped among them.</summary>
    private const int MaxScanned = 500;

    /// <summary>Dedupe key of the <c>recommendation</c> notification of a row.</summary>
    public static string DedupeKey(Guid recommendationId) => $"rec:{recommendationId:D}";

    /// <summary>
    /// The title of a library item the sender sees: a movie or show with a catalogue id (D169 (10): the external id of the
    /// first registered catalogue provider with a valid key). Needs no active provider.
    /// </summary>
    public async Task<SocialResult<RecommendationTarget>> ItemTargetAsync(ItemViewer sender, Guid itemId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sender);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await db.VisibleItemsFor(sender).Where(i => i.Id == itemId)
            .Select(i => new { i.Kind, i.Title, i.EffectiveAgeRating })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null)
            return SocialResult<RecommendationTarget>.Fail(404, SocialErrors.ItemNotFound, "Item not found.");
        if (kinds.DiscoverKindOf(item.Kind) is not { } kind)
            return SocialResult<RecommendationTarget>.Fail(400, SocialErrors.RecommendationKindUnsupported, "Only movies and shows can be recommended.");
        var externalIds = await db.ExternalIds.AsNoTracking().Where(e => e.ItemId == itemId).OrderBy(e => e.Provider).Select(e => new { e.Provider, e.Value })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (catalogue.CatalogueIdOf(externalIds.Select(e => KeyValuePair.Create(e.Provider, e.Value.Trim()))) is not { } catalogueId)
            return SocialResult<RecommendationTarget>.Fail(400, SocialErrors.RecommendationNoTmdbId, "The item has no catalogue id.");
        return SocialResult<RecommendationTarget>.Ok(new RecommendationTarget(kind, catalogueId, item.Title, item.EffectiveAgeRating, true));
    }

    /// <summary>Every active user except the sender who can see the title, by name.</summary>
    public async Task<IReadOnlyList<RecommendationRecipientView>> RecipientsAsync(ItemViewer sender, RecommendationTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(target);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var eligible = await EligibleAsync(db, sender.UserId, target, cancellationToken).ConfigureAwait(false);
        var open = await OpenFromAsync(db, sender.UserId, target, cancellationToken).ConfigureAwait(false);
        return [.. eligible.Values.OrderBy(r => r.NameKey, StringComparer.Ordinal).ThenBy(r => r.Id)
            .Select(r => new RecommendationRecipientView(new UserBrief(r.Id, r.Name, avatars.For(r.Id, r.AvatarFile)), open.Contains(r.Id)))];
    }

    /// <summary>
    /// Recommends the title to every listed user. The note is trimmed (empty = none, at most
    /// <see cref="Recommendation.MaxNoteLength"/>), 1 to <see cref="MaxRecipients"/> distinct users. A user who cannot see the
    /// title, the sender and unknown users get <c>recommendation.recipient_invalid</c>, an open earlier recommendation
    /// <c>recommendation.duplicate</c>; each new one notifies its recipient (dedupe <c>rec:&lt;id&gt;</c>) unless the
    /// recipient blocked the sender (the row is stored, the result does not tell the sender).
    /// </summary>
    public async Task<SocialResult<RecommendationSendView>> SendAsync(ItemViewer sender, RecommendationTarget target, IReadOnlyList<Guid>? userIds, string? note,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(target);
        var trimmed = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        var recipients = userIds?.Distinct().ToList() ?? [];
        var noteText = trimmed is { Length: > Recommendation.MaxNoteLength }
            ? ProblemText.Of("problems.recommendation.note_invalid.length", ("max", Recommendation.MaxNoteLength))
            : null;
        var targetsText = recipients.Count is 0 or > MaxRecipients
            ? ProblemText.Of("problems.recommendation.targets_invalid.count", ("max", MaxRecipients))
            : null;
        if (noteText is not null || targetsText is not null)
        {
            List<ProblemField> fields = [];
            if (targetsText is not null)
                fields.Add(new ProblemField("userIds", targetsText));
            if (noteText is not null)
                fields.Add(new ProblemField("note", noteText));
            return noteText is not null
                ? SocialResult<RecommendationSendView>.Fail(400, SocialErrors.RecommendationNoteInvalid, $"The note holds at most {Recommendation.MaxNoteLength} characters.",
                    noteText, fields)
                : SocialResult<RecommendationSendView>.Fail(400, SocialErrors.RecommendationTargetsInvalid, $"Recommend to 1 to {MaxRecipients} users.",
                    targetsText!, fields);
        }

        Dictionary<Guid, Candidate> eligible;
        string senderName;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            eligible = await EligibleAsync(db, sender.UserId, target, cancellationToken).ConfigureAwait(false);
            senderName = await db.Users.AsNoTracking().Where(u => u.Id == sender.UserId).Select(u => u.Name).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
                ?? string.Empty;
        }

        var results = new List<RecommendationSendResult>();
        foreach (var userId in recipients)
        {
            if (!eligible.TryGetValue(userId, out var candidate))
            {
                results.Add(new RecommendationSendResult(userId, SocialErrors.RecommendationRecipientInvalid, null));
                continue;
            }
            var created = await InsertAsync(sender.UserId, userId, target, trimmed, cancellationToken).ConfigureAwait(false);
            if (created is null)
            {
                results.Add(new RecommendationSendResult(userId, SocialErrors.RecommendationDuplicate, null));
                continue;
            }
            results.Add(new RecommendationSendResult(userId, null, created.Id));
            if (await BlockedByAsync(userId, sender.UserId, cancellationToken).ConfigureAwait(false))
                continue;
            await notifications.PublishAsync(new NotificationDraft(
                userId,
                NotificationKinds.Recommendation,
                DedupeKey(created.Id),
                new JsonObject
                {
                    [RecommendationPayloadKeys.RecommendationId] = created.Id.ToString("D"),
                    [RecommendationPayloadKeys.FromUserId] = sender.UserId.ToString("D"),
                    [RecommendationPayloadKeys.FromName] = senderName,
                    [RecommendationPayloadKeys.Title] = target.Title.Length > MaxPayloadTitle ? target.Title[..MaxPayloadTitle] : target.Title,
                },
                TargetItemId: candidate.ItemId,
                TargetLibraryId: null,
                TargetKind: target.Kind,
                TargetCatalogueId: target.CatalogueId,
                TargetAgeRating: target.AgeRating), cancellationToken).ConfigureAwait(false);
        }
        return SocialResult<RecommendationSendView>.Ok(new RecommendationSendView(results));
    }

    /// <summary>
    /// The viewer's open recommendations the viewer can still see, newest first (at most <see cref="MaxListed"/>): a title
    /// with a visible library item resolves to it; one sent from a library item is hidden without one, a Discover title is
    /// shown within the viewer's age rating; rows from users the viewer blocked are left out. With
    /// <paramref name="libraryId"/> only titles whose visible item stands in that library.
    /// </summary>
    public async Task<IReadOnlyList<RecommendationEntry>> ListAsync(ItemViewer viewer, Guid? libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await SocialBlocks.RecommendationsFor(db, viewer.UserId).Where(r => r.DismissedAt == null)
            .Join(db.Users.AsNoTracking(), r => r.FromUserId, u => u.Id, (r, u) => new { Row = r, u.Name, u.AvatarFile })
            .OrderByDescending(r => r.Row.CreatedAt).ThenByDescending(r => r.Row.Id).Take(MaxScanned)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var local = await VisibleTitlesAsync(db, viewer, [.. rows.Select(r => (r.Row.Kind, CatalogueOf(r.Row)))], cancellationToken).ConfigureAwait(false);

        var result = new List<RecommendationEntry>();
        foreach (var row in rows)
        {
            if (!TryResolve(viewer, row.Row, local, libraryId, out var itemId))
                continue;
            result.Add(new RecommendationEntry(row.Row.Id, new UserBrief(row.Row.FromUserId, row.Name, avatars.For(row.Row.FromUserId, row.AvatarFile)),
                row.Row.Note, row.Row.CreatedAt, row.Row.Kind, CatalogueOf(row.Row), itemId));
            if (result.Count == MaxListed)
                break;
        }
        return result;
    }

    /// <summary>
    /// Reports the note of a recommendation the viewer sees to the admins (<see cref="ContentReports"/>). Sent by the
    /// viewer: 400 <c>social.report_own</c>; unknown, addressed to someone else, dismissed, from a blocked sender or of a
    /// title the viewer no longer sees: 404.
    /// </summary>
    public async Task<SocialResult<bool>> ReportAsync(ItemViewer viewer, Guid recommendationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.Recommendations.AsNoTracking().SingleOrDefaultAsync(r => r.Id == recommendationId, cancellationToken).ConfigureAwait(false);
        if (row is null)
            return NotFound();
        if (row.FromUserId == viewer.UserId)
            return SocialResult<bool>.Fail(400, SocialErrors.ReportOwn, "You cannot report your own recommendation.");
        var shown = await SocialBlocks.RecommendationsFor(db, viewer.UserId).AnyAsync(r => r.Id == recommendationId && r.DismissedAt == null, cancellationToken)
            .ConfigureAwait(false);
        if (!shown)
            return NotFound();
        var local = await VisibleTitlesAsync(db, viewer, [(row.Kind, CatalogueOf(row))], cancellationToken).ConfigureAwait(false);
        if (!TryResolve(viewer, row, local, null, out _))
            return NotFound();
        await ContentReports.RaiseAsync(notices, db, $"recommendation:{recommendationId:D}",
            $"the note of recommendation {recommendationId:D} ({(row.Kind == DiscoverKind.Movie ? "movie" : "show")} {CatalogueOf(row)})", viewer.UserId, row.FromUserId,
            row.Note, cancellationToken).ConfigureAwait(false);
        return SocialResult<bool>.Ok(true);

        static SocialResult<bool> NotFound() => SocialResult<bool>.Fail(404, SocialErrors.RecommendationNotFound, "Recommendation not found.");
    }

    /// <summary>Dismisses an own recommendation (again is fine); <c>false</c> = unknown or foreign.</summary>
    public async Task<bool> DismissAsync(Guid userId, Guid recommendationId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.Recommendations.AnyAsync(r => r.Id == recommendationId && r.ToUserId == userId, cancellationToken).ConfigureAwait(false))
            return false;
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        await db.Recommendations.Where(r => r.Id == recommendationId && r.ToUserId == userId && r.DismissedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.DismissedAt, now), cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Whether the viewer sees the row and as which item: a visible library item of the title (in <paramref name="libraryId"/>
    /// when given), else a Discover title not sent from the shelf within the viewer's age rating.
    /// </summary>
    private static bool TryResolve(ItemViewer viewer, Recommendation row, Dictionary<(DiscoverKind, CatalogueId), List<(Guid Id, Guid LibraryId)>> local, Guid? libraryId,
        out Guid? itemId)
    {
        var items = local.GetValueOrDefault((row.Kind, CatalogueOf(row))) ?? [];
        itemId = null;
        if (libraryId is { } library)
        {
            var inLibrary = items.FirstOrDefault(i => i.LibraryId == library);
            if (inLibrary.Id == Guid.Empty)
                return false;
            itemId = inLibrary.Id;
            return true;
        }
        if (items.Count > 0)
        {
            itemId = items[0].Id;
            return true;
        }
        return !row.FromShelf && (viewer.IsAdmin || viewer.AllowsRating(row.AgeRating));
    }

    private async Task<bool> BlockedByAsync(Guid blockerId, Guid blockedId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await SocialBlocks.BlocksAsync(db, blockerId, blockedId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>null</c> = an open recommendation of this sender, recipient and title exists (also one inserted in parallel).</summary>
    private async Task<Recommendation?> InsertAsync(Guid fromUserId, Guid toUserId, RecommendationTarget target, string? note, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await OpenExistsAsync(db, fromUserId, toUserId, target, cancellationToken).ConfigureAwait(false))
            return null;
        var row = new Recommendation
        {
            FromUserId = fromUserId,
            ToUserId = toUserId,
            Kind = target.Kind,
            CatalogueProvider = target.CatalogueId.Provider,
            CatalogueKey = target.CatalogueId.Key,
            Note = note,
            AgeRating = target.AgeRating,
            FromShelf = target.OnShelf,
            CreatedAt = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow()),
        };
        db.Recommendations.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return row;
        }
        catch (DbUpdateException)
        {
            await using var check = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (await OpenExistsAsync(check, fromUserId, toUserId, target, cancellationToken).ConfigureAwait(false))
                return null;
            throw;
        }
    }

    private static Task<bool> OpenExistsAsync(SnugshelfDbContext db, Guid fromUserId, Guid toUserId, RecommendationTarget target, CancellationToken cancellationToken)
    {
        var (provider, key) = (target.CatalogueId.Provider, target.CatalogueId.Key);
        return db.Recommendations.AnyAsync(r => r.FromUserId == fromUserId && r.ToUserId == toUserId && r.Kind == target.Kind && r.CatalogueProvider == provider
            && r.CatalogueKey == key && r.DismissedAt == null, cancellationToken);
    }

    private static async Task<HashSet<Guid>> OpenFromAsync(SnugshelfDbContext db, Guid fromUserId, RecommendationTarget target, CancellationToken cancellationToken)
    {
        var (provider, key) = (target.CatalogueId.Provider, target.CatalogueId.Key);
        return [.. await db.Recommendations.AsNoTracking()
            .Where(r => r.FromUserId == fromUserId && r.Kind == target.Kind && r.CatalogueProvider == provider && r.CatalogueKey == key && r.DismissedAt == null)
            .Select(r => r.ToUserId).ToListAsync(cancellationToken).ConfigureAwait(false)];
    }

    private static CatalogueId CatalogueOf(Recommendation row) => CatalogueId.FromStored(row.CatalogueProvider, row.CatalogueKey);

    private sealed record Candidate(Guid Id, string Name, string NameKey, string? AvatarFile, Guid? ItemId);

    /// <summary>Active users except the sender who can see the target, with the library item each one sees (when any).</summary>
    private async Task<Dictionary<Guid, Candidate>> EligibleAsync(SnugshelfDbContext db, Guid senderId, RecommendationTarget target, CancellationToken cancellationToken)
    {
        var users = await db.Users.AsNoTracking().Where(u => !u.IsSystem && !u.Disabled && u.Id != senderId)
            .Select(u => new { u.Id, u.Name, u.NameKey, u.AvatarFile }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var titleKinds = kinds.TitlesOf(target.Kind);
        var (provider, key) = (target.CatalogueId.Provider, target.CatalogueId.Key);
        // The system view (every library not being deleted); each user's own view is applied in memory below.
        var items = await db.VisibleItemsFor(ItemViewer.Admin(Guid.Empty))
            .Where(i => i.ParentId == null && titleKinds.Contains(i.Kind) && db.ExternalIds.Any(e => e.ItemId == i.Id && e.Provider == provider && e.Value == key))
            .OrderBy(i => i.Id).Select(i => new { i.Id, i.LibraryId, i.EffectiveAgeRating })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var result = new Dictionary<Guid, Candidate>();
        foreach (var user in users)
        {
            if (await visibility.GetViewerAsync(user.Id, cancellationToken).ConfigureAwait(false) is not { } viewer)
                continue;
            var seen = items.FirstOrDefault(i => viewer.CanSee(i.LibraryId, i.EffectiveAgeRating));
            var canSee = target.OnShelf ? seen is not null : viewer.IsAdmin || viewer.AllowsRating(target.AgeRating);
            if (canSee)
                result[user.Id] = new Candidate(user.Id, user.Name, user.NameKey, user.AvatarFile, seen?.Id);
        }
        return result;
    }

    /// <summary>Per (kind, catalogue id) the top-level movies and shows the viewer sees, by id.</summary>
    private async Task<Dictionary<(DiscoverKind, CatalogueId), List<(Guid Id, Guid LibraryId)>>> VisibleTitlesAsync(SnugshelfDbContext db, ItemViewer viewer,
        IReadOnlyList<(DiscoverKind Kind, CatalogueId CatalogueId)> titles, CancellationToken cancellationToken)
    {
        var result = new Dictionary<(DiscoverKind, CatalogueId), List<(Guid, Guid)>>();
        var keys = titles.Select(t => t.CatalogueId.Key).Distinct(StringComparer.Ordinal).ToList();
        if (keys.Count == 0)
            return result;
        var providers = titles.Select(t => t.CatalogueId.Provider).Distinct(StringComparer.Ordinal).ToList();
        var titleKinds = kinds.Titles();
        var rows = await db.VisibleItemsFor(viewer).Where(i => i.ParentId == null && titleKinds.Contains(i.Kind))
            .Join(db.ExternalIds.Where(e => providers.Contains(e.Provider) && keys.Contains(e.Value)), i => i.Id, e => e.ItemId,
                (i, e) => new { i.Id, i.Kind, i.LibraryId, e.Provider, e.Value })
            .OrderBy(r => r.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in rows)
        {
            var key = (kinds.DiscoverKindOf(row.Kind)!.Value, CatalogueId.FromStored(row.Provider, row.Value));
            if (!result.TryGetValue(key, out var list))
                result[key] = list = [];
            list.Add((row.Id, row.LibraryId));
        }
        return result;
    }
}

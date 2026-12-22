using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Notices;
using Snugshelf.Data.Addons;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Export;
using Snugshelf.Data.LiveTv;
using Snugshelf.Data.Playlists;

namespace Snugshelf.Data.Items;

/// <summary>Job <c>item-purge</c> (Ziel = Item, D53). Eine Ablehnung im Job beendet ihn mit <c>Failed</c> und ihrem Code.</summary>
public sealed class ItemPurgeJobHandler(IItemPurger purger, IAdminNotices notices) : IJobHandler
{
    public string Kind => JobKinds.ItemPurge;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var itemId = context.TargetId ?? throw new JobFailedException(JobErrorsInvalid, "item-purge needs an item.");
        var parameters = context.ReadParameters<ItemPurgeJobParameters>();
        PurgeResult result;
        try
        {
            result = await purger.PurgeItemAsync(itemId, parameters.ActorId, cancellationToken).ConfigureAwait(false);
        }
        catch (AddonFailureException e)
        {
            throw await AddonFailedAsync(notices, e, $"Purging item {itemId}").ConfigureAwait(false);
        }
        if (result.Refusal is { } refusal)
            throw new JobFailedException(refusal.Code, refusal.Message);
    }

    internal const string JobErrorsInvalid = "jobs.invalid_parameters";

    /// <summary>Notice <c>addon.failed</c> scoped to the addon, then the job failure with that code (work package scope item 4).</summary>
    internal static async Task<JobFailedException> AddonFailedAsync(IAdminNotices notices, AddonFailureException failure, string operation)
    {
        var message = $"{operation} failed in addon {failure.AddonId}: {failure.InnerException?.Message}. The operation was rolled back.";
        await notices.RaiseAsync(AdminNoticeSeverity.Error, AddonStoreErrors.Failed, failure.AddonId, message, CancellationToken.None).ConfigureAwait(false);
        return new JobFailedException(AddonStoreErrors.Failed, message);
    }
}

/// <summary>
/// Job <c>library-delete</c> (Ziel = Bibliothek, D53). Scheitert ein Batch, endet der Job mit <c>Failed</c>
/// (<c>library.delete_failed</c>) und einer <c>AdminNotice</c> mit Scope = Bibliothek, <c>DeletingAt</c> bleibt.
/// Ein Abbruch beim Herunterfahren bleibt <c>Interrupted</c>, den setzt der Start fort.
/// </summary>
public sealed class LibraryDeleteJobHandler(IItemPurger purger, IAdminNotices notices) : IJobHandler
{
    public const string FailedCode = "library.delete_failed";

    public string Kind => JobKinds.LibraryDelete;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var libraryId = context.TargetId ?? throw new JobFailedException(ItemPurgeJobHandler.JobErrorsInvalid, "library-delete needs a library.");
        PurgeResult result;
        try
        {
            result = await purger.DeleteLibraryAsync(libraryId, context.ReportProgress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (AddonFailureException e)
        {
            throw await ItemPurgeJobHandler.AddonFailedAsync(notices, e, $"Deleting library {libraryId}").ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Jeder Fehler eines Batches wird zum Hinweis für den Admin, der Job endet mit Failed.
        catch (Exception e)
#pragma warning restore CA1031
        {
            await notices.RaiseAsync(AdminNoticeSeverity.Error, FailedCode, libraryId.ToString(),
                $"Deleting library {libraryId} failed: {e.Message}. Delete it again to continue or cancel the deletion.", CancellationToken.None)
                .ConfigureAwait(false);
            throw new JobFailedException(FailedCode, e.Message);
        }
        if (result.Refusal is { } refusal)
            throw new JobFailedException(refusal.Code, refusal.Message);
    }
}

/// <summary>
/// Startschritt 15 (D53): Bibliotheken mit <c>DeletingAt</c> ohne aktiven <c>library-delete</c> bekommen ihn neu, mit
/// <c>AdminNotice</c> <c>library.delete_resumed</c>. Nicht, wenn der letzte Job <c>Failed</c> ist oder der Nachlauf eines
/// Restores ihn unterbrochen hat (<c>db.restored</c>, D52): Dann entscheidet der Admin.
/// </summary>
public sealed class LibraryDeleteRecovery(IDbContextFactory<SnugshelfDbContext> contexts, IAdminNotices notices) : IModuleJobRecovery
{
    public const string ResumedCode = "library.delete_resumed";

    /// <summary>Wie <c>JobErrors.DbRestored</c> im Host (dort nicht erreichbar).</summary>
    public const string DbRestored = "db.restored";

    public async Task RecoverAsync(IJobScheduler scheduler, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        List<Guid> resume = [];
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var deleting = await db.Libraries.AsNoTracking().Where(l => l.DeletingAt != null).Select(l => l.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var libraryId in deleting)
            {
                var last = await db.Jobs.AsNoTracking()
                    .Where(j => j.Kind == JobKinds.LibraryDelete && j.TargetId == libraryId)
                    .OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id)
                    .Select(j => new { j.State, j.Error }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                if (last is not null && (last.State is JobState.Queued or JobState.WaitingForApproval or JobState.Running or JobState.Failed
                    || (last.State == JobState.Interrupted && last.Error == DbRestored)))
                    continue;
                resume.Add(libraryId);
            }
        }

        foreach (var libraryId in resume)
        {
            await scheduler.EnqueueAsync(new JobRequest(JobKinds.LibraryDelete, JobTargetTypes.Library, libraryId), cancellationToken).ConfigureAwait(false);
            await notices.RaiseAsync(AdminNoticeSeverity.Info, ResumedCode, libraryId.ToString(),
                $"Deleting library {libraryId} was interrupted and continues.", cancellationToken).ConfigureAwait(false);
        }
    }
}

public static class ItemPurgeServices
{
    /// <summary><see cref="IItemPurger"/>, die Jobs <c>item-purge</c> und <c>library-delete</c>, ihre Wiederaufnahme und die Teilnehmer der Historie, des Imports und der Wiedergabe.</summary>
    public static IServiceCollection AddSnugshelfItemPurge(this IServiceCollection services)
    {
        services.AddSingleton<IItemPurger, ItemPurger>();
        // Historie (M2 Welle 0a): Teilnehmer der harten Löschung und des Zusammenführens, Neuaufbau von PlayCount.
        services.AddSingleton<History.IPlayCountRebuilder, History.PlayCountRebuilder>();
        services.AddSingleton<IItemPurgeParticipant, History.HistoryPurgeParticipant>();
        services.AddSingleton<IItemMergeParticipant, History.HistoryMergeParticipant>();
        // Import (M3.5 Welle 0): Import-Events parken bzw. umhängen, Quell-Items und Records.
        services.AddSingleton<IItemPurgeParticipant, Import.ImportPurgeParticipant>();
        services.AddSingleton<IItemMergeParticipant, Import.ImportMergeParticipant>();
        // Wiedergabe (M3 Welle 0a, D80): Sessions und Spurwahl je Serie.
        services.AddSingleton<IItemPurgeParticipant, Playback.PlaybackPurgeParticipant>();
        services.AddSingleton<IItemMergeParticipant, Playback.PlaybackMergeParticipant>();
        // Live TV (D136): after the playback participants, which end and delete channel sessions first.
        services.AddSnugshelfLiveTvData();
        // Lösch-Regeln (M4 Welle 0a, D106): Kandidaten, Behalten-Markierungen, Papierkorb-Zeilen, Aufbewahrung, Export.
        services.AddSnugshelfCleanupData();
        // Playlists (D123): Einträge löschen bzw. ans Ziel hängen, Export.
        services.AddSnugshelfPlaylistData();
        // Feedback I (D155): reviews, collection memberships, library-level rows and the export parts of the social tables.
        services.AddSingleton<IItemPurgeParticipant, ReviewPurgeParticipant>();
        services.AddSingleton<IItemMergeParticipant, ReviewMergeParticipant>();
        services.AddSingleton<IItemMergeParticipant, CollectionMergeParticipant>();
        services.AddSingleton<IItemPurgeParticipant, Libraries.LibraryRowsPurgeParticipant>();
        // Theme music variants (D162): rows of purged items go, a merge drops the source's rows.
        services.AddSingleton<IItemPurgeParticipant, ItemThemePurgeParticipant>();
        services.AddSingleton<IItemMergeParticipant, ItemThemeMergeParticipant>();
        // Addon store (D160, D161): scoped rows on purge, merge policies, addon callbacks, export part, store services.
        services.AddSnugshelfAddonData();
        services.AddSingleton<Export.IUserExportPart, Export.ReviewExportPart>();
        services.AddSingleton<Export.IUserExportPart, Export.RecommendationExportPart>();
        services.AddSingleton<Export.IUserExportPart, Export.UserBlockExportPart>();
        services.AddSingleton<Export.IUserExportPart, Export.NotificationExportPart>();
        services.AddSingleton<Export.IUserExportPart, Export.CollectionExportPart>();
        services.AddSingleton<Export.IUserExportPart, Export.YouTubeExportPart>();
        services.AddSingleton<Export.IUserExportPart, Export.AvatarExportPart>();
        services.AddSnugshelfFeedExport();
        services.AddSingleton<IUserItemStateService, UserItemStateService>();
        services.AddSingleton<IJobHandler, ItemPurgeJobHandler>();
        services.AddSingleton<IJobHandler, LibraryDeleteJobHandler>();
        services.AddSingleton<IModuleJobRecovery, LibraryDeleteRecovery>();
        return services;
    }
}

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Scheduling;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.LiveTv;
using Snugshelf.Data.Security;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Api.Arr;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Libraries;

/// <summary>
/// Eine Bibliothek, wie <c>/libraries</c> sie zeigt. <c>DeletingAt</c> und <c>DeleteJobId</c> sehen nur Admins (GAP-8, D62).
/// <c>Settings</c>: typspezifische Einstellungen (D48, z. B. <c>EpisodeOrdering</c>, <c>FileNumbering</c>, <c>Language</c>).
/// <c>ArrKind</c>: the *arr kind that fills libraries of this type (D145), from its content kind; <c>null</c> for clips.
/// <c>TypeAvailable</c>: the library type is registered at this start (ADDONS.md 9.2); only admins see libraries whose
/// type is not, which are not scanned, refreshed or listed for others until the type's addon is back.
/// </summary>
public sealed record LibraryView(
    Guid Id,
    string Name,
    string Type,
    string RatingCountry,
    string? ScanSchedule,
    DateTimeOffset? HistoryBaselineAt,
    IReadOnlyList<LibraryFolderView> Folders,
    DateTimeOffset? DeletingAt,
    Guid? DeleteJobId,
    JsonObject Settings,
    ArrKind? ArrKind,
    bool TypeAvailable);

public sealed record LibraryFolderView(Guid Id, string Path, DateTimeOffset? InitialScanCompletedAt);

/// <summary>
/// Eingabe für Anlegen und Ändern. Beim Ändern ist <see cref="Type"/> fest, <see cref="Folders"/> die vollständige neue Liste.
/// <see cref="Settings"/> ersetzt die typspezifischen Einstellungen ganz, <c>null</c> lässt sie beim Ändern unverändert.
/// </summary>
public sealed record LibraryInput(
    string? Name,
    string? Type,
    IReadOnlyList<string>? Folders,
    string? RatingCountry,
    string? ScanSchedule,
    JsonObject? Settings = null);

/// <summary>Ergebnis von <see cref="LibraryService.DeleteAsync"/>: <c>202 { jobId }</c> oder ein Fehler.</summary>
public sealed record LibraryDeleteResult(Guid? JobId, int Status, string? Code = null, string? Message = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static LibraryDeleteResult Fail(int status, string code, string message) => new(null, status, code, message);

    public static LibraryDeleteResult Fail(int status, string code, string message, ProblemText text) => new(null, status, code, message, text);
}

public sealed record LibraryResult(LibraryView? Library, int Status, string? Code = null, string? Message = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static LibraryResult Fail(int status, string code, string message) => new(null, status, code, message);

    public static LibraryResult Fail(int status, string code, string message, ProblemText? text, IReadOnlyList<ProblemField>? fields = null) =>
        new(null, status, code, message, text, fields);
}

/// <summary>
/// Bibliotheken anlegen, ändern und lesen (M1 Welle 0, ARCHITECTURE §7 „Libraries“). Löschen (<c>library-delete</c>),
/// Scan und typspezifische Einstellungen kommen mit Welle 1. Sichtbarkeit: Admins alle, User nur mit
/// <see cref="UserLibraryAccess"/> und ohne <c>DeletingAt</c> (D53).
/// </summary>
public sealed partial class LibraryService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ILibraryTypeRegistry libraryTypes,
    IEnumerable<IItemPurgeParticipant> purgeParticipants,
    IEnumerable<ISettingsValidator> settingsValidators,
    IEnumerable<ICoreSettingsImpact> coreImpacts,
    IItemPurger purger,
    IJobScheduler scheduler,
    IJobLock locks,
    IRatingCountryCatalog ratingCountries,
    IItemVisibilityCache visibility,
    IEventBus events,
    Settings.ServerSettingsSnapshot settingsSnapshot,
    IItemKinds kinds,
    TimeProvider time)
{
    public const string NotFoundCode = "library.not_found";
    public const string DeletingCode = "library.deleting";
    public const string NameInvalidCode = "library.name_invalid";
    public const string TypeUnknownCode = "library.type_unknown";
    public const string FoldersRequiredCode = "library.folders_required";
    public const string FolderInvalidCode = "library.folder_invalid";
    public const string FolderNotFoundCode = "library.folder_not_found";
    public const string FolderOverlapCode = "library.folder_overlap";
    public const string RatingCountryInvalidCode = "library.rating_country_invalid";
    public const string RatingCountryUnsupportedCode = "library.rating_country_unsupported";
    public const string ScanScheduleInvalidCode = "library.scan_schedule_invalid";
    public const string BusyCode = "library.busy";
    public const string NotDeletingCode = "library.not_deleting";
    public const string SettingsInvalidCode = LibrarySettingsErrors.SettingsInvalid;
    public const string NoItemsCode = "library.no_items";
    public const string FoldersNotAllowedCode = "library.folders_not_allowed";

    /// <summary>409: the library's type is not registered at this start (its addon is disabled or missing, ADDONS.md 9.2).</summary>
    public const string TypeUnavailableCode = "library.type_unavailable";

    public async Task<IReadOnlyList<LibraryView>> ListAsync(Guid userId, bool isAdmin, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = db.Libraries.AsNoTracking().Include(l => l.Folders).AsQueryable();
        if (!isAdmin)
            query = query.Where(l => l.DeletingAt == null && db.UserLibraryAccess.Any(a => a.UserId == userId && a.LibraryId == l.Id));
        var libraries = await query.OrderBy(l => l.Name).ThenBy(l => l.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (!isAdmin)
            libraries = [.. libraries.Where(l => libraryTypes.IsRegistered(l.Type))];
        var deleteJobs = isAdmin ? await DeleteJobsAsync(db, cancellationToken).ConfigureAwait(false) : new Dictionary<Guid, Guid>();
        return [.. libraries.Select(l => View(l, isAdmin, deleteJobs))];
    }

    public async Task<LibraryView?> GetAsync(Guid id, Guid userId, bool isAdmin, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var library = await db.Libraries.AsNoTracking().Include(l => l.Folders).SingleOrDefaultAsync(l => l.Id == id, cancellationToken).ConfigureAwait(false);
        if (library is null)
            return null;
        if (!isAdmin && (library.DeletingAt is not null || !libraryTypes.IsRegistered(library.Type)
            || !await db.UserLibraryAccess.AnyAsync(a => a.UserId == userId && a.LibraryId == id, cancellationToken).ConfigureAwait(false)))
            return null;
        var deleteJobs = isAdmin ? await DeleteJobsAsync(db, cancellationToken).ConfigureAwait(false) : new Dictionary<Guid, Guid>();
        return View(library, isAdmin, deleteJobs);
    }

    public async Task<LibraryResult> CreateAsync(LibraryInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var type = input.Type?.Trim() ?? string.Empty;
        if (!libraryTypes.IsRegistered(type))
            return LibraryResult.Fail(StatusCodes.Status400BadRequest, TypeUnknownCode, $"Unknown library type '{type}'.",
                ProblemText.Of("problems.library.type_unknown.named", ("type", type)));
        var library = new Library { Name = string.Empty, Type = type, CreatedAt = time.GetUtcNow() };

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await ApplyAsync(db, library, input, isNew: true, cancellationToken).ConfigureAwait(false) is { } error)
            return error;
        db.Libraries.Add(library);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        // The non-admin view of an admin's API key lists every library (D138).
        visibility.InvalidateAll();
        await settingsSnapshot.RefreshLibrarySourcesAsync(cancellationToken).ConfigureAwait(false);
        return new LibraryResult(View(library, isAdmin: true, new Dictionary<Guid, Guid>()), StatusCodes.Status201Created);
    }

    /// <summary>
    /// Ändert eine Bibliothek. Entfernte Ordner: ihre Dateien bekommen <c>MissingSince</c> = jetzt (ohne Massenverlust-Schutz,
    /// ARCHITECTURE §5), die Teilnehmer laufen mit Anlass <see cref="PurgeReason.FolderRemove"/> in derselben Transaktion.
    /// Dafür unter <c>scan:{id}</c>, bei entfernten Ordnern zusätzlich <c>cleanup-run</c> und
    /// <c>trash</c> (D60, D106 (8)), alle per <c>TryAcquire</c>: belegt → 409 <c>library.busy</c> (kein Warten im Request,
    /// D62).
    /// </summary>
    public async Task<LibraryResult> UpdateAsync(Guid id, LibraryInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var scan = await locks.TryAcquireAsync(JobLockKeys.Scan(id), cancellationToken).ConfigureAwait(false);
        if (scan is null)
            return LibraryResult.Fail(StatusCodes.Status409Conflict, BusyCode, "A scan of this library is running.", ProblemText.Of("problems.library.busy.scan_running"));
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var library = await db.Libraries.Include(l => l.Folders).SingleOrDefaultAsync(l => l.Id == id, cancellationToken).ConfigureAwait(false);
        if (library is null)
            return LibraryResult.Fail(StatusCodes.Status404NotFound, NotFoundCode, "Library not found.", ProblemText.Of("problems.library.not_found.admin"));
        if (library.DeletingAt is not null)
            return LibraryResult.Fail(StatusCodes.Status409Conflict, DeletingCode, "The library is being deleted.", ProblemText.Of("problems.library.deleting.admin"));
        if (input.Type is { } type && type.Trim() != library.Type)
            return LibraryResult.Fail(StatusCodes.Status400BadRequest, TypeUnknownCode, "The type of a library cannot change.", ProblemText.Of("problems.library.type_unknown.type_fixed"));
        if (!libraryTypes.IsRegistered(library.Type))
            return LibraryResult.Fail(StatusCodes.Status409Conflict, TypeUnavailableCode, $"The library type '{library.Type}' is not available.",
                ProblemText.Of("problems.library.type_unavailable.named", ("type", library.Type)));

        var before = library.Folders.ToList();
        var settingsBefore = ParseSettings(library.Settings);
        var countryBefore = library.RatingCountry;
        if (await ApplyAsync(db, library, input, isNew: false, cancellationToken).ConfigureAwait(false) is { } error)
            return error;

        var removed = before.Where(f => !library.Folders.Contains(f)).ToList();
        await using var cleanupRun = removed.Count > 0
            ? await locks.TryAcquireAsync(JobLockKeys.CleanupRun, cancellationToken).ConfigureAwait(false) : null;
        await using var trash = cleanupRun is not null
            ? await locks.TryAcquireAsync(JobLockKeys.Trash, cancellationToken).ConfigureAwait(false) : null;
        if (removed.Count > 0 && (cleanupRun is null || trash is null))
            return LibraryResult.Fail(StatusCodes.Status409Conflict, BusyCode, "A cleanup run or trash purge is running.", ProblemText.Of("problems.library.busy.cleanup_running"));
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (removed.Count > 0)
        {
            var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
            var removedIds = removed.Select(f => f.Id).ToList();
            await db.MediaFiles.Where(f => f.LibraryFolderId != null && removedIds.Contains(f.LibraryFolderId.Value) && f.MissingSince == null)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.MissingSince, now), cancellationToken).ConfigureAwait(false);
            foreach (var folder in removed)
            {
                var batch = new PurgeBatch(PurgeReason.FolderRemove, library.Id, [], folder.Id, IsFinal: true);
                foreach (var participant in purgeParticipants)
                    await participant.ApplyAsync(db, batch, cancellationToken).ConfigureAwait(false);
            }
            db.LibraryFolders.RemoveRange(removed);
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        // D48: Ob die neue Einstellung die Identität betrifft, sagt nur der Typ-Handler. RefreshThenRematch → erst die neue
        // Zuordnung per metadata-refresh, danach das Event. Rematch (FileNumbering) stellt direkt einen import-rematch der Bibliothek ein.
        // D66 Punkt 4: Ein neues RatingCountry holt per metadata-refresh die Freigaben des neuen Landes und bewertet neu
        // (keine lokale Neuberechnung). Beides in einem Auftrag, der Scheduler führt wartende zusammen.
        // D169 (4): the core keys add their own impact for every type (the stronger identity impact wins).
        var settingsAfter = ParseSettings(library.Settings);
        var impact = input.Settings is not null && libraryTypes.Find(library.Type) is { } handler
            ? handler.SettingsAffectIdentity(settingsBefore, settingsAfter)
            : IdentityImpact.None;
        var coreRefresh = false;
        if (input.Settings is not null)
        {
            foreach (var core in coreImpacts)
            {
                var coreImpact = core.Of(library.Type, settingsBefore, settingsAfter);
                impact = CoreSettingsImpact.Stronger(impact, coreImpact.Identity);
                coreRefresh |= coreImpact.Refresh;
            }
        }
        var orderingChanged = impact == IdentityImpact.RefreshThenRematch;
        var defaultChanged = kinds.ForLibraryType(library.Type).Any(d => d.Flags.HasFlag(ItemKindFlags.FillerCapable) && d.ContentKind is null)
            && ClipRules.DefaultAgeRating(settingsBefore) != ClipRules.DefaultAgeRating(settingsAfter);
        if (impact == IdentityImpact.Rematch)
        {
            // FileNumbering (D48): kein Refresh, direkt ein gebündelter Neuabgleich der Bibliothek.
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.ImportRematch, null, null,
                new Snugshelf.Core.Import.ImportRematchJobParameters(LibraryIds: [library.Id])), cancellationToken).ConfigureAwait(false);
        }
        if (orderingChanged || coreRefresh || defaultChanged || library.RatingCountry != countryBefore)
        {
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Library, library.Id,
                new MetadataRefreshJobParameters(OrderingChanged: orderingChanged)), cancellationToken).ConfigureAwait(false);
        }
        var deleteJobs = await DeleteJobsAsync(db, cancellationToken).ConfigureAwait(false);
        return new LibraryResult(View(library, isAdmin: true, deleteJobs), StatusCodes.Status200OK);
    }

    /// <summary>
    /// <c>DELETE /libraries/{id}</c> (D53): prüft synchron (offene Sessions → 409 <c>item.in_use</c>), setzt
    /// <c>DeletingAt</c> und schreibt <c>LibraryDeleted</c> in derselben Transaktion, stellt dann <c>library-delete</c> ein.
    /// Steht <c>DeletingAt</c> schon (gescheiterter Job, Restore), setzt ein erneutes <c>DELETE</c> nur fort.
    /// Läuft schon ein <c>library-delete</c> → 409 <c>library.deleting</c>.
    /// </summary>
    public async Task<LibraryDeleteResult> DeleteAsync(Guid id, Guid actorId, CancellationToken cancellationToken)
    {
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var library = await db.Libraries.SingleOrDefaultAsync(l => l.Id == id, cancellationToken).ConfigureAwait(false);
            if (library is null)
                return LibraryDeleteResult.Fail(StatusCodes.Status404NotFound, NotFoundCode, "Library not found.", ProblemText.Of("problems.library.not_found.admin"));
            if (await ActiveDeleteJobAsync(db, id, cancellationToken).ConfigureAwait(false))
                return LibraryDeleteResult.Fail(StatusCodes.Status409Conflict, DeletingCode, "The library is already being deleted.", ProblemText.Of("problems.library.deleting.already"));
            if (await purger.CheckLibraryAsync(id, cancellationToken).ConfigureAwait(false) is { } refusal)
                return new LibraryDeleteResult(null, StatusCodes.Status409Conflict, refusal.Code, refusal.Message, refusal.Text, refusal.Fields);
            if (library.DeletingAt is null)
            {
                var now = time.GetUtcNow();
                library.DeletingAt = now;
                var items = await db.Items.CountAsync(i => i.LibraryId == id, cancellationToken).ConfigureAwait(false);
                SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.LibraryDeleted,
                    new JsonObject { ["libraryId"] = id.ToString(), ["name"] = library.Name, ["items"] = items }, ActorId: actorId), now);
                try
                {
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateConcurrencyException)
                {
                    return LibraryDeleteResult.Fail(StatusCodes.Status409Conflict, DeletingCode, "The library is already being deleted.", ProblemText.Of("problems.library.deleting.already"));
                }
                // Nach dem Commit: Die Items der Bibliothek sind ab jetzt für niemanden sichtbar (Item-Teil des Caches).
                visibility.InvalidateAll();
                events.Publish(new LibraryAvailabilityChanged(id));
                await settingsSnapshot.RefreshLibrarySourcesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        var job = await scheduler.EnqueueAsync(new JobRequest(JobKinds.LibraryDelete, JobTargetTypes.Library, id), cancellationToken).ConfigureAwait(false);
        return new LibraryDeleteResult(job.JobId, StatusCodes.Status202Accepted);
    }

    /// <summary>
    /// <c>POST /libraries/{id}/cancel-delete</c> (D53): hebt <c>DeletingAt</c> auf, solange kein <c>library-delete</c>
    /// <c>Queued</c> oder <c>Running</c> ist, schreibt <c>LibraryDeleteCancelled</c> und stellt einen Scan ein. Was frühere
    /// Batches gelöscht haben, findet der Scan als neue Items wieder, ohne Historie.
    /// </summary>
    public async Task<LibraryResult> CancelDeleteAsync(Guid id, Guid actorId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var library = await db.Libraries.Include(l => l.Folders).SingleOrDefaultAsync(l => l.Id == id, cancellationToken).ConfigureAwait(false);
        if (library is null)
            return LibraryResult.Fail(StatusCodes.Status404NotFound, NotFoundCode, "Library not found.", ProblemText.Of("problems.library.not_found.admin"));
        if (library.DeletingAt is null)
            return LibraryResult.Fail(StatusCodes.Status409Conflict, NotDeletingCode, "The library is not being deleted.");
        if (await ActiveDeleteJobAsync(db, id, cancellationToken).ConfigureAwait(false))
            return LibraryResult.Fail(StatusCodes.Status409Conflict, DeletingCode, "A library-delete job is queued or running.", ProblemText.Of("problems.library.deleting.job_running"));
        library.DeletingAt = null;
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.LibraryDeleteCancelled,
            new JsonObject { ["libraryId"] = id.ToString(), ["name"] = library.Name }, ActorId: actorId), time.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return LibraryResult.Fail(StatusCodes.Status409Conflict, DeletingCode, "The library changed in the meantime.", ProblemText.Of("problems.library.deleting.changed"));
        }
        visibility.InvalidateAll();
        events.Publish(new LibraryAvailabilityChanged(id));
        await settingsSnapshot.RefreshLibrarySourcesAsync(cancellationToken).ConfigureAwait(false);
        if (libraryTypes.Find(library.Type) is { HasItems: true })
        {
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.Scan, JobTargetTypes.Library, id,
                new ScanJobParameters(Trigger: ScanTriggers.CancelDelete)), cancellationToken).ConfigureAwait(false);
        }
        return new LibraryResult(View(library, isAdmin: true, new Dictionary<Guid, Guid>()), StatusCodes.Status200OK);
    }

    private static Task<bool> ActiveDeleteJobAsync(SnugshelfDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Jobs.AnyAsync(j => j.Kind == JobKinds.LibraryDelete && j.TargetId == id
            && (j.State == JobState.Queued || j.State == JobState.Running), cancellationToken);

    /// <summary>
    /// Schlüssel in <c>Library.Settings</c> stehen bei den eingebauten Typen und denen der First-Party-Addons in PascalCase (DATA_MODEL, z. B. <c>EpisodeOrdering</c>),
    /// die Handler lesen sie so. Clients mit camelCase-Serialisierung schicken <c>episodeOrdering</c>: Der erste Buchstabe wird groß.
    /// Any other addon type (or a type no handler serves at this start, which only an addon can be) gets its keys exactly as sent,
    /// except the core keys of <see cref="CoreLibrarySettings.Keys"/>, which every type stores in PascalCase (D169 (4)).
    /// </summary>
    private static JsonObject CanonicalSettings(ILibraryTypeHandler? handler, JsonObject settings) =>
        CoreLibrarySettings.Canonicalize(settings, allKeys: handler is not null && (handler.AddonId is not { } addonId || FirstPartyBundleContents.IsFirstPartyId(addonId)));

    private static JsonObject? ParseSettings(string? json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private async Task<LibraryResult?> ApplyAsync(SnugshelfDbContext db, Library library, LibraryInput input, bool isNew, CancellationToken cancellationToken)
    {
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > Library.MaxNameLength)
            return LibraryResult.Fail(StatusCodes.Status400BadRequest, NameInvalidCode, $"The name needs 1 to {Library.MaxNameLength} characters.",
                ProblemText.Of("problems.library.name_invalid.length", ("max", Library.MaxNameLength)));

        var country = (input.RatingCountry ?? (isNew ? "US" : library.RatingCountry)).Trim().ToUpperInvariant();
        if (!CountryPattern().IsMatch(country))
            return LibraryResult.Fail(StatusCodes.Status400BadRequest, RatingCountryInvalidCode, "The rating country is an ISO 3166-1 alpha-2 code.");
        // Abgelehnt wird nur ein neues oder geändertes Land ohne Tabelle (D66 Punkt 11): Eine Bibliothek mit gespeichertem
        // Land ohne Tabelle bleibt bearbeitbar. Der Standard US hat eine Tabelle.
        if ((isNew || country != library.RatingCountry) && !ratingCountries.Countries.Contains(country, StringComparer.Ordinal))
            return LibraryResult.Fail(StatusCodes.Status400BadRequest, RatingCountryUnsupportedCode, $"There is no age rating table for {country}.",
                ProblemText.Of("problems.library.rating_country_unsupported.named", ("country", country)));

        var schedule = string.IsNullOrWhiteSpace(input.ScanSchedule) ? null : input.ScanSchedule.Trim();
        // Fünf Felder wie jeder Zeitplan, den ein Admin eingibt (CronPlan). Sekunden nahm die alte Prüfung an, der Scan
        // wertete sie aber nie aus.
        if (schedule is not null && !CronPlan.TryParse(schedule, out _, out _))
            return LibraryResult.Fail(StatusCodes.Status400BadRequest, ScanScheduleInvalidCode, "The scan schedule is not a valid cron expression with five fields.");

        var handler = libraryTypes.Find(library.Type);
        if (schedule is not null && handler is { HasItems: false })
            return LibraryResult.Fail(StatusCodes.Status400BadRequest, ScanScheduleInvalidCode, "Libraries of this type are not scanned.", ProblemText.Of("problems.library.scan_schedule_invalid.not_scanned"));
        var hasFolders = handler?.HasFolders ?? true;
        if (!hasFolders && input.Folders is { Count: > 0 })
            return LibraryResult.Fail(StatusCodes.Status400BadRequest, FoldersNotAllowedCode, "Libraries of this type have no folders.");
        if (hasFolders && input.Folders is not { Count: > 0 })
            return LibraryResult.Fail(StatusCodes.Status400BadRequest, FoldersRequiredCode, "A library needs at least one folder.");
        var paths = new List<string>();
        foreach (var raw in input.Folders ?? [])
        {
            if (LibraryPaths.Normalize(raw) is not { } path)
                return LibraryResult.Fail(StatusCodes.Status400BadRequest, FolderInvalidCode, $"'{raw}' is not an absolute path.",
                    ProblemText.Of("problems.library.folder_invalid.path", ("path", raw)));
            if (!Directory.Exists(path))
                return LibraryResult.Fail(StatusCodes.Status400BadRequest, FolderNotFoundCode, $"Folder '{path}' does not exist or is not readable.",
                    ProblemText.Of("problems.library.folder_not_found.path", ("path", path)));
            if (paths.FirstOrDefault(p => LibraryPaths.Overlaps(p, path)) is { } clash)
                return LibraryResult.Fail(StatusCodes.Status409Conflict, FolderOverlapCode, $"Folders '{clash}' and '{path}' overlap.",
                    ProblemText.Of("problems.library.folder_overlap.paths", ("path", path), ("otherPath", clash)));
            paths.Add(path);
        }
        var others = await db.LibraryFolders.AsNoTracking().Where(f => f.LibraryId != library.Id).Select(f => f.Path)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var path in paths)
        {
            if (others.FirstOrDefault(o => LibraryPaths.Overlaps(o, path)) is { } clash)
                return LibraryResult.Fail(StatusCodes.Status409Conflict, FolderOverlapCode, $"Folder '{path}' overlaps '{clash}' of another library.",
                    ProblemText.Of("problems.library.folder_overlap.other_library", ("path", path), ("otherPath", clash)));
        }

        if (input.Settings is { } rawSettings)
        {
            var typeSettings = CanonicalSettings(handler, rawSettings);
            if (handler?.ValidateLibrarySettings(typeSettings) is { } refused)
                return SettingsRefusal(refused);
            foreach (var validator in settingsValidators)
            {
                if (validator.ValidateLibrarySettings(library, typeSettings) is { } invalid)
                    return SettingsRefusal(invalid);
            }
            var json = typeSettings.ToJsonString();
            if (json.Length > 8000)
                return LibraryResult.Fail(StatusCodes.Status400BadRequest, SettingsInvalidCode, "The settings are too large.", ProblemText.Of("problems.library.settings_invalid.libraries_too_large"));
            library.Settings = json;
        }

        library.Name = name;
        library.RatingCountry = country;
        library.ScanSchedule = schedule;
        foreach (var gone in library.Folders.Where(f => !paths.Contains(f.Path, StringComparer.Ordinal)).ToList())
            library.Folders.Remove(gone);
        foreach (var path in paths.Where(p => library.Folders.All(f => f.Path != p)))
            library.Folders.Add(new LibraryFolder { LibraryId = library.Id, Path = path });
        return null;
    }

    /// <summary>
    /// A refused setting answers its code and text; its field becomes <c>errors["settings.&lt;key&gt;"]</c>, the JSON path of
    /// the settings key in the body (D173 "Settings fields").
    /// </summary>
    private static LibraryResult SettingsRefusal(SettingsError error) =>
        LibraryResult.Fail(StatusCodes.Status400BadRequest, error.Code, error.Message, error.Text,
            error.Field is { } field ? [field with { Name = "settings." + field.Name }] : null);

    private static async Task<Dictionary<Guid, Guid>> DeleteJobsAsync(SnugshelfDbContext db, CancellationToken cancellationToken) =>
        await db.Jobs.AsNoTracking()
            .Where(j => j.Kind == JobKinds.LibraryDelete && j.TargetId != null
                && (j.State == JobState.Queued || j.State == JobState.Running))
            .ToDictionaryAsync(j => j.TargetId!.Value, j => j.Id, cancellationToken).ConfigureAwait(false);

    private LibraryView View(Library library, bool isAdmin, IReadOnlyDictionary<Guid, Guid> deleteJobs) => new(
        library.Id,
        library.Name,
        library.Type,
        library.RatingCountry,
        library.ScanSchedule,
        library.HistoryBaselineAt,
        [.. library.Folders.OrderBy(f => f.Path, StringComparer.Ordinal).Select(f => new LibraryFolderView(f.Id, f.Path, f.InitialScanCompletedAt))],
        isAdmin ? library.DeletingAt : null,
        isAdmin && deleteJobs.TryGetValue(library.Id, out var jobId) ? jobId : null,
        ParseSettings(library.Settings) ?? [],
        ArrKindOf(libraryTypes.ContentKindOf(library.Type)),
        libraryTypes.IsRegistered(library.Type));

    private static ArrKind? ArrKindOf(ContentKind? content) => content switch
    {
        ContentKind.Movie => ArrKind.Radarr,
        ContentKind.Series => ArrKind.Sonarr,
        _ => null,
    };

    [GeneratedRegex("^[A-Z]{2}$")]
    private static partial Regex CountryPattern();
}

/// <summary>Pfade der Bibliotheksordner: absolut, normalisiert, ohne abschließenden Trenner, Vergleich ordinal.</summary>
public static class LibraryPaths
{
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw.Trim()))
            return null;
        var full = Path.GetFullPath(raw.Trim());
        var root = Path.GetPathRoot(full) ?? string.Empty;
        return full.Length > root.Length ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
    }

    /// <summary>Gleich oder einer liegt im anderen.</summary>
    public static bool Overlaps(string a, string b) => a == b || Contains(a, b) || Contains(b, a);

    /// <summary>Liegt <paramref name="path"/> in <paramref name="folder"/> (oder ist er es)?</summary>
    public static bool Contains(string folder, string path)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(path);
        if (path == folder)
            return true;
        var prefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal);
    }
}

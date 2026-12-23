using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Import.Runs;
using Snugshelf.Import.Sources;

namespace Snugshelf.Import.Rematch;

/// <summary>
/// Quell-Items und manuelle Zuordnung (IMPORT „Matching“ › „Manuelle Zuordnung“, D49), Logik der
/// <c>ImportMatchEndpoints</c>. Prüft synchron und stellt <c>import-rematch</c> ein (<c>202 { jobId }</c>), wartet nie auf
/// den Lock. Erlaubt auch bei archivierten Quellen. Vorschläge nur über Titel + Jahr, nie automatisch übernommen.
/// </summary>
public sealed class ImportMatchService(IDbContextFactory<SnugshelfDbContext> contexts, IJobScheduler scheduler, IItemKinds kinds)
{
    public const int DefaultLimit = 100;
    public const int MaxLimit = 500;
    public const int MaxBatch = 500;
    public const int MaxSuggestions = 5;

    private const int Chunk = 500;

    public async Task<ImportResult<ImportSourceItemPage>> ListAsync(Guid sourceId, ImportMatchStatus? status, ImportMatchedBy? matchedBy, string? cursor,
        int? limit, CancellationToken cancellationToken)
    {
        Guid? after = null;
        if (!string.IsNullOrEmpty(cursor))
        {
            if (!Guid.TryParse(cursor, out var parsed))
                return ImportResult<ImportSourceItemPage>.Fail(StatusCodes.Status400BadRequest, ImportSourceService.BadRequestCode, "The cursor is invalid.",
                    ProblemText.Of("problems.request.invalid.import_cursor"));
            after = parsed;
        }
        var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.ImportSources.AnyAsync(s => s.Id == sourceId, cancellationToken).ConfigureAwait(false))
            return ImportResult<ImportSourceItemPage>.Fail(StatusCodes.Status404NotFound, ImportErrors.SourceNotFound, "Import source not found.");
        var query = db.ImportSourceItems.AsNoTracking().Where(s => s.ImportSourceId == sourceId);
        if (status is { } st)
            query = query.Where(s => s.Status == st);
        if (matchedBy is { } by)
            query = query.Where(s => s.MatchedBy == by);
        if (after is { } a)
            query = query.Where(s => s.Id > a);
        var rows = await query.OrderBy(s => s.Id).Take(take + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var next = rows.Count > take ? rows[take - 1].Id.ToString() : null;
        if (rows.Count > take)
            rows.RemoveAt(take);

        var suggestions = await SuggestAsync(db, kinds, sourceId, rows.Where(r => r.Status != ImportMatchStatus.Matched && r.Title is { Length: > 0 }).ToList(), cancellationToken)
            .ConfigureAwait(false);
        var views = rows.Select(r => new ImportSourceItemView(r.Id, r.SourceItemKey, r.SourceLibraryKey, r.Kind, r.Status, r.MatchedBy, r.ItemId, r.Title, r.Year,
            r.SourcePath, RematchJson.ParseObject(r.SourceExternalIds) ?? [],
            r.MatchedBy == ImportMatchedBy.Manual && r.IdentityHash != ImportRecordUpdater.StoredHash(r), r.MissingSince,
            suggestions.GetValueOrDefault(r.Id) ?? [])).ToList();
        return ImportResult<ImportSourceItemPage>.Ok(new ImportSourceItemPage(views, next));
    }

    /// <summary><c>PUT …/items/{sourceItemId}/match</c>.</summary>
    public async Task<ImportResult<JobEnqueueResult>> MatchAsync(Guid sourceId, Guid sourceItemId, Guid? itemId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await RowAsync(db, sourceId, sourceItemId, cancellationToken).ConfigureAwait(false) is not { } row)
            return NotFound<JobEnqueueResult>();
        var scope = (await SourceScope.LoadAsync(db, sourceId, cancellationToken).ConfigureAwait(false))!;
        if (await ImportRematchJob.CheckAssignmentAsync(db, kinds, scope, row, itemId, cancellationToken).ConfigureAwait(false) is { } code)
            return Reject<JobEnqueueResult>(code);
        return ImportResult<JobEnqueueResult>.Ok(await EnqueueAsync(new ImportRematchJobParameters(Assignments: [new ManualMatchAssignment(sourceItemId, itemId)]),
            cancellationToken).ConfigureAwait(false), StatusCodes.Status202Accepted);
    }

    /// <summary><c>DELETE …/items/{sourceItemId}/match</c>: nur manuelle Zuordnungen, danach lokaler Neuabgleich.</summary>
    public async Task<ImportResult<JobEnqueueResult>> UnmatchAsync(Guid sourceId, Guid sourceItemId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await RowAsync(db, sourceId, sourceItemId, cancellationToken).ConfigureAwait(false) is not { } row)
            return NotFound<JobEnqueueResult>();
        if (row.MatchedBy != ImportMatchedBy.Manual)
            return ImportResult<JobEnqueueResult>.Fail(StatusCodes.Status409Conflict, ImportErrors.MatchNotManual, "The source item is not matched manually.");
        return ImportResult<JobEnqueueResult>.Ok(await EnqueueAsync(new ImportRematchJobParameters(SourceItemIds: [sourceItemId]), cancellationToken)
            .ConfigureAwait(false), StatusCodes.Status202Accepted);
    }

    /// <summary>
    /// <c>POST …/items/match</c>: synchron alles oder nichts (Fehler je Eintrag in <see cref="ManualMatchBatchResult.Errors"/>),
    /// dann ein Job.
    /// </summary>
    public async Task<ManualMatchBatchResult> MatchManyAsync(Guid sourceId, ManualMatchBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var entries = batch.Items ?? [];
        if (entries.Count > MaxBatch)
            return ManualMatchBatchResult.Fail(StatusCodes.Status400BadRequest, ImportErrors.BatchTooLarge, $"At most {MaxBatch} assignments at once.",
                ProblemText.Of("problems.import.batch_too_large.limit", ("max", MaxBatch)));
        if (entries.GroupBy(e => e.SourceItemId).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return ManualMatchBatchResult.Fail(StatusCodes.Status400BadRequest, ImportErrors.BatchDuplicate, $"The source item {twice.Key} is given twice.");
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.ImportSources.AnyAsync(s => s.Id == sourceId, cancellationToken).ConfigureAwait(false))
            return ManualMatchBatchResult.Fail(StatusCodes.Status404NotFound, ImportErrors.SourceNotFound, "Import source not found.");
        var scope = (await SourceScope.LoadAsync(db, sourceId, cancellationToken).ConfigureAwait(false))!;
        var rows = new Dictionary<Guid, StoredSourceItem>();
        foreach (var chunk in entries.Select(e => e.SourceItemId).Chunk(Chunk))
        {
            var list = chunk.ToList();
            foreach (var row in await db.ImportSourceItems.AsNoTracking().Where(s => s.ImportSourceId == sourceId && list.Contains(s.Id))
                .Select(StoredSourceItem.Projection).ToListAsync(cancellationToken).ConfigureAwait(false))
                rows[row.Id] = row;
        }
        var errors = new List<ManualMatchBatchError>();
        foreach (var entry in entries)
        {
            if (!rows.TryGetValue(entry.SourceItemId, out var row))
                errors.Add(new ManualMatchBatchError(entry.SourceItemId, ImportErrors.SourceItemNotFound));
            else if (await ImportRematchJob.CheckAssignmentAsync(db, kinds, scope, row, entry.ItemId, cancellationToken).ConfigureAwait(false) is { } code)
                errors.Add(new ManualMatchBatchError(entry.SourceItemId, code));
        }
        if (errors.Count > 0)
            return ManualMatchBatchResult.Fail(StatusCodes.Status400BadRequest, ImportErrors.BatchInvalid, "Some assignments are invalid, none was applied.",
                ProblemText.Of("problems.import.batch_invalid.count", ("count", errors.Count)), errors);
        if (entries.Count == 0)
            return ManualMatchBatchResult.Fail(StatusCodes.Status400BadRequest, ImportSourceService.BadRequestCode, "The list is empty.",
                ProblemText.Of("problems.request.invalid.import_match_empty"));
        var job = await EnqueueAsync(new ImportRematchJobParameters(Assignments: [.. entries]), cancellationToken).ConfigureAwait(false);
        return new ManualMatchBatchResult(job, StatusCodes.Status202Accepted, null, null, []);
    }

    private Task<JobEnqueueResult> EnqueueAsync(ImportRematchJobParameters parameters, CancellationToken cancellationToken) =>
        scheduler.EnqueueAsync(JobRequest.Create(JobKinds.ImportRematch, null, null, parameters), cancellationToken);

    private static async Task<StoredSourceItem?> RowAsync(SnugshelfDbContext db, Guid sourceId, Guid sourceItemId, CancellationToken cancellationToken) =>
        await db.ImportSourceItems.AsNoTracking().Where(s => s.Id == sourceItemId && s.ImportSourceId == sourceId)
            .Select(StoredSourceItem.Projection).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    private static ImportResult<T> NotFound<T>()
        where T : class => ImportResult<T>.Fail(StatusCodes.Status404NotFound, ImportErrors.SourceItemNotFound, "Source item not found in this source.");

    private static ImportResult<T> Reject<T>(string code)
        where T : class => code switch
        {
            ImportErrors.ItemNotFound => ImportResult<T>.Fail(StatusCodes.Status400BadRequest, code, "Item not found."),
            ImportErrors.KindMismatch => ImportResult<T>.Fail(StatusCodes.Status400BadRequest, code, "The item has another kind than the source item."),
            _ => ImportResult<T>.Fail(StatusCodes.Status409Conflict, code, "The item is removed or outside the libraries mapped for this source library."),
        };

    /// <summary>Vorschläge: aktive Items gleicher Art in der abgebildeten Bibliothek, Titel gleich (ohne Groß-/Kleinschreibung), Jahr gleich, wenn bekannt.</summary>
    private static async Task<Dictionary<Guid, IReadOnlyList<Guid>>> SuggestAsync(SnugshelfDbContext db, IItemKinds kinds, Guid sourceId, List<ImportSourceItem> rows,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, IReadOnlyList<Guid>>();
        if (rows.Count == 0)
            return result;
        var scope = await SourceScope.LoadAsync(db, sourceId, cancellationToken).ConfigureAwait(false);
        if (scope is null)
            return result;
        var libraries = rows.Select(r => scope.LibraryOf(r.SourceLibraryKey)?.LibraryId).OfType<Guid>().Distinct().ToList();
        var titles = rows.Select(r => r.Title!.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();
        if (libraries.Count == 0)
            return result;
        var items = await db.Items.AsNoTracking()
            .Where(i => libraries.Contains(i.LibraryId) && i.RemovedAt == null && titles.Contains(i.Title.ToLower()))
            .Select(i => new { i.Id, i.LibraryId, i.Kind, i.Title, i.Year }).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in rows)
        {
            var library = scope.LibraryOf(row.SourceLibraryKey)?.LibraryId;
            var found = items.Where(i => i.LibraryId == library && kinds.ImportKindOf(i.Kind) == row.Kind
                    && string.Equals(i.Title, row.Title, StringComparison.OrdinalIgnoreCase) && (row.Year is null || i.Year is null || i.Year == row.Year))
                .OrderBy(i => i.Id).Take(MaxSuggestions).Select(i => i.Id).ToList();
            if (found.Count > 0)
                result[row.Id] = found;
        }
        return result;
    }
}

/// <summary>
/// Ergebnis der Sammel-Route: Job oder Fehler, bei <see cref="ImportErrors.BatchInvalid"/> je Eintrag. <see cref="Errors"/>
/// stays the problem's <c>errors</c> list; <see cref="Text"/> is the server text of its <c>detail</c> (D173).
/// </summary>
public sealed record ManualMatchBatchResult(JobEnqueueResult? Job, int Status, string? Code, string? Message, IReadOnlyList<ManualMatchBatchError> Errors,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static ManualMatchBatchResult Fail(int status, string code, string message) => new(null, status, code, message, []);

    public static ManualMatchBatchResult Fail(int status, string code, string message, ProblemText text, IReadOnlyList<ManualMatchBatchError>? errors = null) =>
        new(null, status, code, message, errors ?? [], text);
}

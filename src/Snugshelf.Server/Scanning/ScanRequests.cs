using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Server.Libraries;

namespace Snugshelf.Server.Scanning;

/// <summary>Body von <c>POST /libraries/{id}/scan</c>. Ohne <see cref="Folders"/> ein Voll-Scan, sonst ein Teil-Scan dieser Ordner.</summary>
public sealed record ScanStartRequest(IReadOnlyList<string>? Folders = null);

/// <summary>Ergebnis der Prüfung vor dem Einstellen (Scan und Refresh der Bibliothek).</summary>
public sealed record ScanStartResult(Guid? JobId, int Status, string? Code, string? Message,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static ScanStartResult Fail(int status, string code, string message, ProblemText text) => new(null, status, code, message, text);
}

/// <summary>
/// Manueller Scan (ARCHITECTURE §7) und Refresh der Bibliothek: prüft synchron und stellt den Job <c>scan</c> bzw.
/// <c>metadata-refresh</c> ein (<c>202 { jobId }</c>). Ein wartender
/// Scan derselben Bibliothek wird zusammengeführt (D62), dann kommt dessen <c>jobId</c>.
/// </summary>
public static class ScanRequests
{
    /// <summary>Ein Teil-Scan-Ordner liegt in keinem Bibliotheksordner (Dateizugriff nur unterhalb der Bibliotheksordner).</summary>
    public const string FolderOutsideLibraryCode = "scan.folder_outside_library";

    public static async Task<ScanStartResult> StartAsync(
        Guid libraryId, ScanStartRequest? request, IDbContextFactory<SnugshelfDbContext> contexts, IJobScheduler scheduler,
        ILibraryTypeRegistry libraryTypes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(scheduler);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var library = await db.Libraries.AsNoTracking().Include(l => l.Folders)
            .SingleOrDefaultAsync(l => l.Id == libraryId, cancellationToken).ConfigureAwait(false);
        if (library is null || library.DeletingAt is not null)
            return Refusal(library);
        if (WithoutItems(library, libraryTypes) is { } noItems)
            return noItems;

        List<string>? folders = null;
        if (request?.Folders is { Count: > 0 } requested)
        {
            folders = [];
            foreach (var raw in requested)
            {
                if (LibraryPaths.Normalize(raw) is not { } path || !library.Folders.Any(f => LibraryPaths.Contains(f.Path, path)))
                    return ScanStartResult.Fail(StatusCodes.Status400BadRequest, FolderOutsideLibraryCode, $"'{raw}' is not inside a folder of this library.",
                        ProblemText.Of("problems.scan.folder_outside_library.path", ("path", raw)));
                folders.Add(path);
            }
        }

        var result = await scheduler.EnqueueAsync(
            JobRequest.Create(JobKinds.Scan, JobTargetTypes.Library, libraryId, new ScanJobParameters(folders, ScanTriggers.Manual)),
            cancellationToken).ConfigureAwait(false);
        return new ScanStartResult(result.JobId, StatusCodes.Status202Accepted, null, null);
    }

    /// <summary>
    /// Refresh der ganzen Bibliothek (<c>POST /libraries/{id}/refresh</c>, Job <c>metadata-refresh</c> ohne <c>ItemIds</c>):
    /// prüft alle obersten Items und führt so auch Doppel zusammen, die vor M2 entstanden sind (D75, D79). Ein wartender
    /// Refresh derselben Bibliothek wird zusammengeführt.
    /// </summary>
    public static async Task<ScanStartResult> RefreshAsync(
        Guid libraryId, IDbContextFactory<SnugshelfDbContext> contexts, IJobScheduler scheduler, ILibraryTypeRegistry libraryTypes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(scheduler);
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var library = await db.Libraries.AsNoTracking().SingleOrDefaultAsync(l => l.Id == libraryId, cancellationToken).ConfigureAwait(false);
            if (library is null || library.DeletingAt is not null)
                return Refusal(library);
            if (WithoutItems(library, libraryTypes) is { } noItems)
                return noItems;
        }
        var result = await scheduler.EnqueueAsync(
            JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Library, libraryId, new MetadataRefreshJobParameters()),
            cancellationToken).ConfigureAwait(false);
        return new ScanStartResult(result.JobId, StatusCodes.Status202Accepted, null, null);
    }

    /// <summary><c>POST /libraries/{id}/trickplay</c> (D126): alle Vorschaubilder der Bibliothek neu, auch gemerkte Fehlschläge.</summary>
    public static async Task<ScanStartResult> TrickplayAsync(
        Guid libraryId, IDbContextFactory<SnugshelfDbContext> contexts, IJobScheduler scheduler, ILibraryTypeRegistry libraryTypes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(scheduler);
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var library = await db.Libraries.AsNoTracking().SingleOrDefaultAsync(l => l.Id == libraryId, cancellationToken).ConfigureAwait(false);
            if (library is null || library.DeletingAt is not null)
                return Refusal(library);
            if (WithoutItems(library, libraryTypes) is { } noItems)
                return noItems;
        }
        var result = await scheduler.EnqueueAsync(
            JobRequest.Create(JobKinds.Trickplay, JobTargetTypes.Library, libraryId, new Core.Playback.TrickplayJobParameters(Force: true)),
            cancellationToken).ConfigureAwait(false);
        return new ScanStartResult(result.JobId, StatusCodes.Status202Accepted, null, null);
    }

    /// <summary>
    /// A library type without items (YouTube, D155) has nothing to scan, refresh or preview: 409 <c>library.no_items</c>;
    /// a type not registered at this start (ADDONS.md 9.2): 409 <c>library.type_unavailable</c>.
    /// </summary>
    private static ScanStartResult? WithoutItems(Core.Entities.Library library, ILibraryTypeRegistry libraryTypes) =>
        libraryTypes.Find(library.Type) switch
        {
            null => ScanStartResult.Fail(StatusCodes.Status409Conflict, LibraryService.TypeUnavailableCode,
                $"The library type '{library.Type}' is not available.", ProblemText.Of("problems.library.type_unavailable.named", ("type", library.Type))),
            { HasItems: false } => new ScanStartResult(null, StatusCodes.Status409Conflict, LibraryService.NoItemsCode, "Libraries of this type hold no items."),
            _ => null,
        };

    /// <summary>
    /// Gemeinsame Ablehnung der von Hand gestarteten Bibliotheks-Jobs, nur für <c>library is null || DeletingAt is not null</c>:
    /// unbekannt → 404, im Löschen → 409.
    /// </summary>
    private static ScanStartResult Refusal(Core.Entities.Library? library) =>
        library is null
            ? ScanStartResult.Fail(StatusCodes.Status404NotFound, LibraryService.NotFoundCode, "Library not found.", ProblemText.Of("problems.library.not_found.admin"))
            : ScanStartResult.Fail(StatusCodes.Status409Conflict, LibraryService.DeletingCode, "The library is being deleted.", ProblemText.Of("problems.library.deleting.admin"));
}

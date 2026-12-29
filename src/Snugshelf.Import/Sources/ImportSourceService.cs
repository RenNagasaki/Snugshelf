using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Paths;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Scheduling;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Import.Registries;
using Snugshelf.Import.Sources.Jobs;

namespace Snugshelf.Import.Sources;

/// <summary>Ergebnis eines Aufrufs des Quellen-Dienstes: Wert und HTTP-Status oder ein Fehler mit Code aus <see cref="ImportErrors"/>.</summary>
public sealed record ImportResult<T>(T? Value, int Status, string? Code = null, string? Message = null, ProblemText? Text = null,
    IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
    where T : class
{
    public static ImportResult<T> Fail(int status, string code, string message) => new(null, status, code, message);

    public static ImportResult<T> Fail(int status, string code, string message, ProblemText? text) => new(null, status, code, message, text);

    public static ImportResult<T> Ok(T value, int status = StatusCodes.Status200OK) => new(value, status);
}

/// <summary>Antwort von <c>DELETE /import/sources/{id}</c>: archiviert (<see cref="JobId"/> leer) oder <c>import-purge</c> eingestellt.</summary>
public sealed record ImportSourceRemoval(Guid? JobId);

/// <summary>
/// Lebenszyklus der Import-Quellen (Plan <c>m35-sources</c>, IMPORT „Ablauf“ 1 bis 3, „Quelle entfernen“, D44, D46):
/// Anlegen nach erfolgreichem Test, Ändern, Archivieren samt <c>purge</c>, Reaktivieren, Test, Accounts. Verbindungen nur
/// über <see cref="ImportSourceConnections"/>, Handler nur über <see cref="IImportSources"/>, Instanz-Prüfung über
/// <see cref="ISourceInstanceGuard"/>. Nur Admins (die Endpunkte prüfen die Rolle). Tokens kommen nie in eine Antwort.
/// </summary>
public sealed class ImportSourceService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ImportSourceConnections connections,
    IImportSources sources,
    IImportSourceSnapshots snapshots,
    IImportSourceRegistry registry,
    ISourceInstanceGuard guard,
    IJobScheduler scheduler,
    TimeProvider time,
    IItemKinds kinds)
{
    /// <summary>Largest account picture taken for an invitation preset (the avatar upload limit is above it).</summary>
    public const int MaxPictureBytes = 10 * 1024 * 1024;

    /// <summary>Allgemeiner Eingabefehler (wie <c>ProblemCodes.BadRequest</c> im Host, D85 Punkt 5).</summary>
    public const string BadRequestCode = "request.invalid";

    public const int MaxPathMappings = 50;

    public const int MaxNameLength = 200;

    public const int MinImportAgeHours = 1;

    public const int MaxImportAgeHours = 720;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<ImportSourceView>> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var all = await db.ImportSources.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        var views = new List<ImportSourceView>(all.Count);
        foreach (var source in all.OrderBy(s => s.ArchivedAt is not null).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id))
            views.Add(await ViewAsync(db, source, registry.AvailableFor(snapshot, source.Type) is not null, cancellationToken).ConfigureAwait(false));
        return views;
    }

    public async Task<ImportSourceView?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var source = await db.ImportSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false);
        if (source is null)
            return null;
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        return await ViewAsync(db, source, registry.AvailableFor(snapshot, source.Type) is not null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>GET /import/source-types</c>: the types available now in registry order (built-ins first), with addon id, WebUI
    /// label key and capabilities.
    /// </summary>
    public async Task<IReadOnlyList<ImportSourceTypeView>> ListTypesAsync(CancellationToken cancellationToken)
    {
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        return [.. registry.Available(snapshot).Select(i => new ImportSourceTypeView(i.Type, i.AddonId, LabelKey(i), i.Capabilities))];
    }

    /// <summary>The WebUI label key of a type: <c>types.&lt;type&gt;</c> for a built-in, <c>importSources.&lt;name&gt;</c> of its addon otherwise.</summary>
    public static string LabelKey(ImportSourceTypeInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return info.BuiltIn ? "types." + info.Type : "importSources." + info.Type[(info.AddonId.Length + 1)..];
    }

    public async Task<ImportResult<ImportSourceView>> CreateAsync(ImportSourceCreate input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Type is null || registry.Find(input.Type) is null)
            return Fail<ImportSourceView>(StatusCodes.Status400BadRequest, ImportErrors.SourceTypeUnknown, $"No import source of type '{input.Type}'.",
                ProblemText.Of("problems.import.source_type_unknown.admin"));
        if (await HandleAsync(input.Type, cancellationToken).ConfigureAwait(false) is not { } handle)
            return Unavailable<ImportSourceView>(input.Type);
        if (Name(input.Name) is not { } name)
            return BadName<ImportSourceView>();
        if (ParseUrl(input.Url) is not { } url)
            return BadUrl<ImportSourceView>();
        if (CheckAgeHours(input.MaxImportAgeHours) is { } ageError)
            return Fail<ImportSourceView>(StatusCodes.Status400BadRequest, BadRequestCode, ageError, AgeHoursText);
        string? schedule = null;
        if (input.Schedule is not null)
        {
            if (!CronPlan.TryParse(input.Schedule, out var plan, out var cronError))
                return Fail<ImportSourceView>(StatusCodes.Status400BadRequest, ImportErrors.ScheduleInvalid, cronError);
            schedule = plan.Text;
        }

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var source = new ImportSource
        {
            Type = input.Type,
            Name = name,
            SourceInstanceKey = string.Empty,
            Schedule = schedule,
            ParallelMode = input.ParallelMode,
            MaxImportAgeHours = input.MaxImportAgeHours ?? 6,
            CreatedAt = time.GetUtcNow(),
        };
        var stored = new SourceConnection(url, Token(input.Token));
        var tested = await TestConnectionAsync(db, source, handle.Source, stored, cancellationToken).ConfigureAwait(false);
        if (tested.Error is { } testError)
            return Fail<ImportSourceView>(StatusCodes.Status400BadRequest, testError.Code, testError.Message, testError.Text);
        var info = tested.Info!;

        switch (await guard.CheckNewAsync(db, source.Type, info.SourceInstanceKey, cancellationToken).ConfigureAwait(false))
        {
            case SourceInstanceCheck.Exists:
                return Fail<ImportSourceView>(StatusCodes.Status409Conflict, ImportErrors.SourceExists, "A source for this server already exists.");
            case SourceInstanceCheck.Archived:
                return Fail<ImportSourceView>(StatusCodes.Status409Conflict, ImportErrors.SourceArchived, "This server belongs to an archived source. Reactivate it instead.",
                    ProblemText.Of("problems.import.source_archived.same_server"));
        }
        source.SourceInstanceKey = info.SourceInstanceKey;
        source.Platform = info.Platform;
        if (MappingsJson(input.PathMappings ?? []) is not { } mappings)
            return BadMappings<ImportSourceView>();
        source.PathMappings = mappings.Json;
        source.ConfigEncrypted = connections.Protect(stored);

        db.ImportSources.Add(source);
        if (await ReplaceLibrariesAsync(db, kinds, source.Id, input.Libraries ?? [], cancellationToken).ConfigureAwait(false) is { } libraryError)
            return Fail<ImportSourceView>(libraryError.Status, libraryError.Code, libraryError.Message, libraryError.Text);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ImportResult<ImportSourceView>.Ok(await ViewAsync(db, source, true, cancellationToken).ConfigureAwait(false), StatusCodes.Status201Created);
    }

    public async Task<ImportResult<ImportSourceView>> UpdateAsync(Guid id, ImportSourceUpdate input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var source = await db.ImportSources.SingleOrDefaultAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false);
        if (source is null)
            return NotFound<ImportSourceView>();
        if (await HandleAsync(source.Type, cancellationToken).ConfigureAwait(false) is not { } handle)
            return Unavailable<ImportSourceView>(source.Type);

        if (source.ArchivedAt is not null && (input.Name is not null || input.Url is not null || input.Token is not null || input.Schedule is not null
            || input.ClearSchedule || input.ParallelMode is not null || input.MaxImportAgeHours is not null || input.AcceptNewInstance))
            return Fail<ImportSourceView>(StatusCodes.Status400BadRequest, ImportErrors.SourceArchivedReadonly,
                "An archived source only takes pathMappings and libraries.");

        if (input.Name is not null)
        {
            if (Name(input.Name) is not { } name)
                return BadName<ImportSourceView>();
            source.Name = name;
        }
        if (input.Schedule is not null && input.ClearSchedule)
            return Fail<ImportSourceView>(StatusCodes.Status400BadRequest, BadRequestCode, "Give either schedule or clearSchedule.",
                ProblemText.Of("problems.request.invalid.import_schedule_or_clear"));
        if (input.Schedule is not null)
        {
            if (!CronPlan.TryParse(input.Schedule, out var plan, out var cronError))
                return Fail<ImportSourceView>(StatusCodes.Status400BadRequest, ImportErrors.ScheduleInvalid, cronError);
            source.Schedule = plan.Text;
        }
        if (input.ClearSchedule)
            source.Schedule = null;
        if (CheckAgeHours(input.MaxImportAgeHours) is { } ageError)
            return Fail<ImportSourceView>(StatusCodes.Status400BadRequest, BadRequestCode, ageError, AgeHoursText);
        if (input.MaxImportAgeHours is { } hours)
            source.MaxImportAgeHours = hours;
        if (input.ParallelMode is { } parallel)
            source.ParallelMode = parallel;

        if (input.Url is not null || input.Token is not null || input.AcceptNewInstance)
        {
            var current = connections.ReadStored(source);
            Uri? url = current?.Url;
            if (input.Url is not null && (url = ParseUrl(input.Url)) is null)
                return BadUrl<ImportSourceView>();
            if (url is null)
                return Fail<ImportSourceView>(StatusCodes.Status400BadRequest, ImportErrors.SourceUnreachable, "The stored connection cannot be read, give the URL again.",
                    ProblemText.Of("problems.import.source_unreachable.stored_connection"));
            var stored = new SourceConnection(url, input.Token is not null ? Token(input.Token) : current?.Token);
            var tested = await TestConnectionAsync(db, source, handle.Source, stored, cancellationToken).ConfigureAwait(false);
            if (tested.Error is { } testError)
                return Fail<ImportSourceView>(StatusCodes.Status400BadRequest, testError.Code, testError.Message, testError.Text);
            if (InstanceProblem<ImportSourceView>(await guard.CheckExistingAsync(db, source, tested.Info!.SourceInstanceKey, input.AcceptNewInstance, cancellationToken)
                .ConfigureAwait(false)) is { } instanceError)
                return instanceError;
            source.Platform = tested.Info.Platform;
            source.ConfigEncrypted = connections.Protect(stored);
        }

        if (input.PathMappings is not null)
        {
            if (MappingsJson(input.PathMappings) is not { } mappings)
                return BadMappings<ImportSourceView>();
            source.PathMappings = mappings.Json;
        }
        if (input.Libraries is not null
            && await ReplaceLibrariesAsync(db, kinds, source.Id, input.Libraries, cancellationToken).ConfigureAwait(false) is { } libraryError)
            return Fail<ImportSourceView>(libraryError.Status, libraryError.Code, libraryError.Message, libraryError.Text);

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ImportResult<ImportSourceView>.Ok(await ViewAsync(db, source, true, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Archiviert die Quelle (D44: Verbindung und Zeitplan weg, <c>ParallelMode</c> aus, Audit <c>ImportSourceArchived</c>),
    /// mit <paramref name="purge"/> zusätzlich Job <c>import-purge</c>. Eine schon archivierte Quelle bleibt, wie sie ist.
    /// </summary>
    public async Task<ImportResult<ImportSourceRemoval>> ArchiveAsync(Guid id, bool purge, Guid actorId, string? ip, CancellationToken cancellationToken)
    {
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var source = await db.ImportSources.SingleOrDefaultAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false);
            if (source is null)
                return NotFound<ImportSourceRemoval>();
            if (source.ArchivedAt is null)
            {
                var now = time.GetUtcNow();
                source.ArchivedAt = now;
                source.ConfigEncrypted = null;
                source.Schedule = null;
                source.ParallelMode = false;
                SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.ImportSourceArchived,
                    new JsonObject { ["importSourceId"] = source.Id, ["type"] = source.Type }, ActorId: actorId, Ip: ip), now);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        if (!purge)
            return ImportResult<ImportSourceRemoval>.Ok(new ImportSourceRemoval(null), StatusCodes.Status204NoContent);
        var job = await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.ImportPurge, JobTargetTypes.ImportSource, id, new ImportPurgeJobParameters(actorId)),
            cancellationToken).ConfigureAwait(false);
        return ImportResult<ImportSourceRemoval>.Ok(new ImportSourceRemoval(job.JobId), StatusCodes.Status202Accepted);
    }

    /// <summary>Reaktivieren (D46): neue Verbindung, gleiche Id, Instanz-Prüfung, Audit <c>ImportSourceReactivated</c>.</summary>
    public async Task<ImportResult<ImportSourceView>> ReactivateAsync(Guid id, ImportSourceReactivate input, Guid actorId, string? ip, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var source = await db.ImportSources.SingleOrDefaultAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false);
        if (source is null)
            return NotFound<ImportSourceView>();
        if (source.ArchivedAt is null)
            return Fail<ImportSourceView>(StatusCodes.Status409Conflict, ImportErrors.SourceNotArchived, "The source is not archived.");
        if (await HandleAsync(source.Type, cancellationToken).ConfigureAwait(false) is not { } handle)
            return Unavailable<ImportSourceView>(source.Type);
        if (ParseUrl(input.Url) is not { } url)
            return BadUrl<ImportSourceView>();

        var archivedAt = source.ArchivedAt;
        // Als aktive Quelle prüfen: Die Token-Datei gilt nur für die einzige nicht archivierte Plex-Quelle (ARCHITECTURE §9).
        source.ArchivedAt = null;
        var stored = new SourceConnection(url, Token(input.Token));
        if (stored.Token is null && !await connections.UsesTokenFileAsync(db, source, cancellationToken).ConfigureAwait(false))
        {
            source.ArchivedAt = archivedAt;
            return Fail<ImportSourceView>(StatusCodes.Status400BadRequest, ImportErrors.TokenRequired, "A token is required to reactivate this source.");
        }
        var tested = await TestConnectionAsync(db, source, handle.Source, stored, cancellationToken).ConfigureAwait(false);
        if (tested.Error is { } testError)
            return Fail<ImportSourceView>(StatusCodes.Status400BadRequest, testError.Code, testError.Message, testError.Text);
        var check = await guard.CheckExistingAsync(db, source, tested.Info!.SourceInstanceKey, input.AcceptNewInstance, cancellationToken).ConfigureAwait(false);
        if (InstanceProblem<ImportSourceView>(check) is { } instanceError)
            return instanceError;

        var now = time.GetUtcNow();
        source.Platform = tested.Info.Platform;
        source.ConfigEncrypted = connections.Protect(stored);
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.ImportSourceReactivated,
            new JsonObject { ["importSourceId"] = source.Id, ["type"] = source.Type, ["newInstance"] = check == SourceInstanceCheck.Replaced },
            ActorId: actorId, Ip: ip), now);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ImportResult<ImportSourceView>.Ok(await ViewAsync(db, source, true, cancellationToken).ConfigureAwait(false));
    }

    /// <summary><c>POST …/test</c>: erreicht die Quelle, vergleicht den Instanz-Schlüssel, aktualisiert <c>Platform</c>.</summary>
    public async Task<ImportResult<ImportSourceTestView>> TestAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var source = await db.ImportSources.SingleOrDefaultAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false);
        if (source is null)
            return NotFound<ImportSourceTestView>();
        var reached = await ReachAsync(db, source, cancellationToken).ConfigureAwait(false);
        if (reached.Error is { } error)
            return ImportResult<ImportSourceTestView>.Fail(error.Status, error.Code, error.Message, error.Text);
        SourceInfo info;
        try
        {
            info = await reached.Handle!.Source.TestAsync(reached.Connection!, cancellationToken).ConfigureAwait(false);
        }
        catch (SourceUnavailableException e)
        {
            return ImportResult<ImportSourceTestView>.Fail(StatusCodes.Status400BadRequest, e.Code, e.Message, AdminSourceText(e.Code));
        }
        var matches = await guard.CheckExistingAsync(db, source, info.SourceInstanceKey, acceptNewInstance: false, cancellationToken).ConfigureAwait(false)
            == SourceInstanceCheck.Ok;
        source.Platform = info.Platform;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var mapped = await db.ImportSourceLibraries.AsNoTracking().Where(l => l.ImportSourceId == id)
            .ToDictionaryAsync(l => l.SourceLibraryKey, l => l.LibraryId, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        var libraries = info.Libraries
            .Select(l => new SourceLibraryView(l.Key, l.Name, l.Kind, mapped.TryGetValue(l.Key, out var libraryId) ? libraryId : null))
            .ToList();
        return ImportResult<ImportSourceTestView>.Ok(new ImportSourceTestView(info.SourceInstanceKey, info.Version, info.Platform, matches, libraries));
    }

    /// <summary>Accounts der Quelle mit gespeicherter Zuordnung und Vorschlag (gleicher Name oder Mail, nie gespeichert).</summary>
    public async Task<ImportResult<IReadOnlyList<ImportAccountView>>> GetAccountsAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var read = await ReadAccountsAsync(db, id, cancellationToken).ConfigureAwait(false);
        if (read.Error is { } error)
            return ImportResult<IReadOnlyList<ImportAccountView>>.Fail(error.Status, error.Code, error.Message, error.Text);
        return ImportResult<IReadOnlyList<ImportAccountView>>.Ok(await AccountViewsAsync(db, id, read.Accounts!, time.GetUtcNow(), cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Speichert die genannten Zuordnungen (<c>userId</c> <c>null</c> = überspringen). Nur Accounts, die die Quelle meldet; while
    /// the source's type is not available (ADDONS.md 9.2) without a source call, only accounts with a stored mapping.
    /// </summary>
    public async Task<ImportResult<IReadOnlyList<ImportAccountView>>> UpdateAccountsAsync(Guid id, ImportAccountMapUpdate input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var read = await MappingAccountsAsync(db, id, cancellationToken).ConfigureAwait(false);
        if (read.Error is { } error)
            return ImportResult<IReadOnlyList<ImportAccountView>>.Fail(error.Status, error.Code, error.Message, error.Text);
        var assignments = input.Accounts ?? [];
        var known = read.Accounts!.Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        if (assignments.Any(a => a?.SourceAccountKey is null))
            return ImportResult<IReadOnlyList<ImportAccountView>>.Fail(StatusCodes.Status400BadRequest, BadRequestCode, "Every entry needs a sourceAccountKey.",
                ProblemText.Of("problems.request.invalid.import_account_key_missing"));
        if (assignments.GroupBy(a => a.SourceAccountKey, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return ImportResult<IReadOnlyList<ImportAccountView>>.Fail(StatusCodes.Status400BadRequest, BadRequestCode, $"The account '{twice.Key}' is given twice.",
                ProblemText.Of("problems.request.invalid.import_account_twice"));
        if (assignments.FirstOrDefault(a => !known.Contains(a.SourceAccountKey)) is { } unknown)
            return ImportResult<IReadOnlyList<ImportAccountView>>.Fail(StatusCodes.Status400BadRequest, BadRequestCode, $"The source has no account '{unknown.SourceAccountKey}'.",
                ProblemText.Of("problems.request.invalid.import_account_unknown"));
        var userIds = assignments.Where(a => a.UserId is not null).Select(a => a.UserId!.Value).Distinct().ToList();
        var existing = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id) && !u.IsSystem).CountAsync(cancellationToken).ConfigureAwait(false);
        if (existing != userIds.Count)
            return ImportResult<IReadOnlyList<ImportAccountView>>.Fail(StatusCodes.Status400BadRequest, BadRequestCode, "Unknown user in the mapping.",
                ProblemText.Of("problems.request.invalid.import_user_unknown"));

        var keys = assignments.Select(a => a.SourceAccountKey).ToList();
        var stored = await db.ImportAccountMaps.Where(m => m.ImportSourceId == id && keys.Contains(m.SourceAccountKey))
            .ToDictionaryAsync(m => m.SourceAccountKey, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        foreach (var assignment in assignments)
        {
            if (stored.TryGetValue(assignment.SourceAccountKey, out var map))
                map.UserId = assignment.UserId;
            else
                db.ImportAccountMaps.Add(new ImportAccountMap { ImportSourceId = id, SourceAccountKey = assignment.SourceAccountKey, UserId = assignment.UserId });
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var fromMaps = read.Handle is null;
        var accounts = fromMaps ? await StoredAccountsAsync(db, id, cancellationToken).ConfigureAwait(false) : read.Accounts!;
        return ImportResult<IReadOnlyList<ImportAccountView>>.Ok(
            await AccountViewsAsync(db, id, accounts, time.GetUtcNow(), cancellationToken, suggest: !fromMaps).ConfigureAwait(false));
    }

    private sealed record Failure(int Status, string Code, string Message, ProblemText? Text = null);

    private sealed record Reached(ImportSourceHandle? Handle, SourceConnection? Connection, Failure? Error);

    private sealed record Tested(SourceInfo? Info, Failure? Error);

    private sealed record AccountsRead(IReadOnlyList<SourceAccount>? Accounts, ImportSourceHandle? Handle, Failure? Error);

    /// <summary>The handle of a source type available now, <c>null</c> for a type without one.</summary>
    private async Task<ImportSourceHandle?> HandleAsync(string type, CancellationToken cancellationToken)
    {
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        return sources.TryGet(type, snapshot, out var handle) ? handle : null;
    }

    /// <summary>Handler und Verbindung einer gespeicherten Quelle: archiviert → 409, ohne lesbare Verbindung → 400 unreachable.</summary>
    private async Task<Reached> ReachAsync(SnugshelfDbContext db, ImportSource source, CancellationToken cancellationToken)
    {
        if (source.ArchivedAt is not null)
            return new(null, null, new(StatusCodes.Status409Conflict, ImportErrors.SourceArchived, "The source is archived."));
        if (await HandleAsync(source.Type, cancellationToken).ConfigureAwait(false) is not { } handle)
            return new(null, null, UnavailableFailure(source.Type));
        var connection = await connections.ResolveAsync(db, source, cancellationToken).ConfigureAwait(false);
        return connection is null
            ? new(null, null, new(StatusCodes.Status400BadRequest, ImportErrors.SourceUnreachable, "The stored connection cannot be read.",
                ProblemText.Of("problems.import.source_unreachable.stored_connection")))
            : new(handle, connection, null);
    }

    /// <summary>
    /// The accounts a mapping may name: those the source reports, or while its type is not available the accounts with a
    /// stored mapping (no source call; <see cref="AccountsRead.Handle"/> stays <c>null</c>).
    /// </summary>
    private async Task<AccountsRead> MappingAccountsAsync(SnugshelfDbContext db, Guid id, CancellationToken cancellationToken)
    {
        var source = await db.ImportSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false);
        if (source is null || source.ArchivedAt is not null || await HandleAsync(source.Type, cancellationToken).ConfigureAwait(false) is not null)
            return await ReadAccountsAsync(db, id, cancellationToken).ConfigureAwait(false);
        return new(await StoredAccountsAsync(db, id, cancellationToken).ConfigureAwait(false), null, null);
    }

    /// <summary>Accounts known only from the stored mapping: the key as name, no mail, access <see cref="SourceAccountAccess.Unavailable"/>.</summary>
    private static async Task<IReadOnlyList<SourceAccount>> StoredAccountsAsync(SnugshelfDbContext db, Guid id, CancellationToken cancellationToken)
    {
        var keys = await db.ImportAccountMaps.AsNoTracking().Where(m => m.ImportSourceId == id).Select(m => m.SourceAccountKey)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. keys.Order(StringComparer.Ordinal).Select(k => new SourceAccount(k, k, null, SourceAccountAccess.Unavailable))];
    }

    private async Task<AccountsRead> ReadAccountsAsync(SnugshelfDbContext db, Guid id, CancellationToken cancellationToken)
    {
        var source = await db.ImportSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false);
        if (source is null)
            return new(null, null, new(StatusCodes.Status404NotFound, ImportErrors.SourceNotFound, "Import source not found."));
        var reached = await ReachAsync(db, source, cancellationToken).ConfigureAwait(false);
        if (reached.Error is not null)
            return new(null, null, reached.Error);
        try
        {
            var accounts = new List<SourceAccount>();
            await foreach (var account in reached.Handle!.Source.GetAccountsAsync(reached.Connection!, cancellationToken).ConfigureAwait(false))
                accounts.Add(account);
            return new(accounts, reached.Handle, null);
        }
        catch (SourceUnavailableException e)
        {
            return new(null, null, new(StatusCodes.Status400BadRequest, e.Code, e.Message, AdminSourceText(e.Code)));
        }
    }

    /// <summary>
    /// "Invite as new user" (D155 (o)): name and picture of an unmapped account for the invitation preset. 404
    /// <see cref="ImportErrors.AccountNotFound"/> for an account the source does not report, 409
    /// <see cref="ImportErrors.AccountMapped"/> when it is mapped to a user. The picture is best effort (<c>null</c> on failure).
    /// </summary>
    public async Task<ImportResult<AccountInvitationDraft>> PrepareInvitationAsync(Guid id, string accountKey, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var read = await ReadAccountsAsync(db, id, cancellationToken).ConfigureAwait(false);
        if (read.Error is { } error)
            return ImportResult<AccountInvitationDraft>.Fail(error.Status, error.Code, error.Message, error.Text);
        if (read.Accounts!.FirstOrDefault(a => a.Key == accountKey) is not { } account)
            return ImportResult<AccountInvitationDraft>.Fail(StatusCodes.Status404NotFound, ImportErrors.AccountNotFound, $"The source has no account '{accountKey}'.");
        if (await db.ImportAccountMaps.AsNoTracking().AnyAsync(m => m.ImportSourceId == id && m.SourceAccountKey == accountKey && m.UserId != null, cancellationToken).ConfigureAwait(false))
            return ImportResult<AccountInvitationDraft>.Fail(StatusCodes.Status409Conflict, ImportErrors.AccountMapped, "The account is already mapped to a user.");
        var source = await db.ImportSources.AsNoTracking().SingleAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false);
        var connection = (await connections.ResolveAsync(db, source, cancellationToken).ConfigureAwait(false))!;
        var name = account.Name;
        byte[]? picture = null;
        if (read.Handle!.AccountProfiles is { } profiles)
        {
            try
            {
                if (await profiles.GetAsync(connection, account, cancellationToken).ConfigureAwait(false) is { } profile)
                {
                    name = string.IsNullOrWhiteSpace(profile.Name) ? name : profile.Name;
                    if (profile.Picture is { } url)
                        picture = await profiles.DownloadPictureAsync(url, MaxPictureBytes, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (SourceUnavailableException)
            {
                // The account list answered, only the profile service did not: invite with the account name and no picture.
            }
        }
        name = name.Trim();
        return ImportResult<AccountInvitationDraft>.Ok(new AccountInvitationDraft(name.Length <= User.MaxNameLength ? name : name[..User.MaxNameLength], picture));
    }

    private static async Task<IReadOnlyList<ImportAccountView>> AccountViewsAsync(
        SnugshelfDbContext db, Guid id, IReadOnlyList<SourceAccount> accounts, DateTimeOffset now, CancellationToken cancellationToken, bool suggest = true)
    {
        var maps = await db.ImportAccountMaps.AsNoTracking().Where(m => m.ImportSourceId == id)
            .ToDictionaryAsync(m => m.SourceAccountKey, m => m.UserId, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        var invitations = (await db.Invitations.AsNoTracking().Where(i => i.ImportSourceId == id && i.UsedAt == null && i.SourceAccountKey != null)
                .Select(i => new { i.SourceAccountKey, i.ExpiresAt, i.CreatedAt }).ToListAsync(cancellationToken).ConfigureAwait(false))
            .GroupBy(i => i.SourceAccountKey!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(i => i.CreatedAt).First().ExpiresAt, StringComparer.Ordinal);
        var users = await db.Users.AsNoTracking().Where(u => !u.IsSystem).Select(u => new { u.Id, u.NameKey, u.Email })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. accounts.Select(a =>
            {
                var nameKey = !suggest || string.IsNullOrWhiteSpace(a.Name) ? null : User.NormalizeName(a.Name);
                var candidates = users.Where(u => (nameKey is not null && u.NameKey == nameKey)
                    || (!string.IsNullOrWhiteSpace(a.Email) && string.Equals(u.Email, a.Email.Trim(), StringComparison.OrdinalIgnoreCase)))
                    .Select(u => u.Id).Distinct().ToList();
                var mapped = maps.TryGetValue(a.Key, out var userId);
                DateTimeOffset? invitation = !(mapped && userId is not null) && invitations.TryGetValue(a.Key, out var expires) ? expires : null;
                var state = invitation is null ? ImportInvitationState.None : invitation > now ? ImportInvitationState.Pending : ImportInvitationState.Expired;
                return new ImportAccountView(a.Key, a.Name, a.Access, mapped, mapped ? userId : null, candidates.Count == 1 ? candidates[0] : null, state, invitation);
            }),
        ];
    }

    /// <summary>
    /// Test mit einer neuen Verbindung (Anlegen, <c>PUT</c>, Reaktivieren): wirksames Token über
    /// <see cref="ImportSourceConnections.EffectiveAsync"/>, damit die Regel der Token-Datei nur dort steht.
    /// </summary>
    private async Task<Tested> TestConnectionAsync(SnugshelfDbContext db, ImportSource source, IWatchHistorySource handler, SourceConnection stored, CancellationToken cancellationToken)
    {
        var effective = await connections.EffectiveAsync(db, source, stored, cancellationToken).ConfigureAwait(false);
        try
        {
            return new(await handler.TestAsync(effective, cancellationToken).ConfigureAwait(false), null);
        }
        catch (SourceUnavailableException e)
        {
            return new(null, new(StatusCodes.Status400BadRequest, e.Code, e.Message, AdminSourceText(e.Code)));
        }
    }

    private async Task<ImportSourceView> ViewAsync(SnugshelfDbContext db, ImportSource source, bool typeAvailable, CancellationToken cancellationToken)
    {
        var connection = await connections.ResolveAsync(db, source, cancellationToken).ConfigureAwait(false);
        var libraries = await db.ImportSourceLibraries.AsNoTracking().Where(l => l.ImportSourceId == source.Id)
            .Select(l => new ImportSourceLibraryView(l.SourceLibraryKey, l.LibraryId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ImportSourceView(
            source.Id,
            source.Type,
            source.Name,
            source.SourceInstanceKey,
            source.Platform,
            connection?.Url.ToString(),
            !string.IsNullOrEmpty(connection?.Token),
            ReadMappings(source.PathMappings),
            [.. libraries.OrderBy(l => l.SourceLibraryKey, StringComparer.Ordinal)],
            source.Schedule,
            source.ParallelMode,
            source.MaxImportAgeHours,
            source.LastRunAt,
            source.LastSuccessAt,
            source.ArchivedAt,
            source.CreatedAt,
            typeAvailable);
    }

    /// <summary>Liest <c>ImportSource.PathMappings</c> (JSON-Liste von <see cref="PathMapping"/>).</summary>
    public static IReadOnlyList<PathMapping> ReadMappings(string json) =>
        JsonSerializer.Deserialize<List<PathMapping>>(json, Json) ?? [];

    /// <summary>
    /// Ersetzt die Bibliotheks-Zuordnung. Doppelte Quell-Bibliothek → 409, unbekannte Bibliothek → 400. Import targets need a
    /// library type with a <see cref="ItemKindFlags.Listed"/> kind (D165), so a type not registered at this start is refused too.
    /// </summary>
    private static async Task<Failure?> ReplaceLibrariesAsync(SnugshelfDbContext db, IItemKinds kinds, Guid sourceId, IReadOnlyList<ImportSourceLibraryView> libraries, CancellationToken cancellationToken)
    {
        if (libraries.Any(l => l is null || string.IsNullOrWhiteSpace(l.SourceLibraryKey)))
            return new(StatusCodes.Status400BadRequest, BadRequestCode, "Every library mapping needs a sourceLibraryKey and a libraryId.",
                ProblemText.Of("problems.request.invalid.import_library_key_missing"));
        if (libraries.GroupBy(l => l.SourceLibraryKey, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return new(StatusCodes.Status409Conflict, ImportErrors.SourceLibraryMapped, $"The source library '{twice.Key}' is mapped twice.");
        var ids = libraries.Select(l => l.LibraryId).Distinct().ToList();
        var types = await db.Libraries.AsNoTracking().Where(l => ids.Contains(l.Id) && l.DeletingAt == null).Select(l => l.Type)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (types.Count != ids.Count)
            return new(StatusCodes.Status400BadRequest, BadRequestCode, "Unknown library in the mapping.",
                ProblemText.Of("problems.request.invalid.import_library_unknown"));
        var targets = kinds.LibraryTypesWith(ItemKindFlags.Listed);
        if (types.Where(t => !targets.Contains(t, StringComparer.Ordinal)).ToList() is { Count: > 0 } refused)
        {
            return refused.Intersect(kinds.LibraryTypesWith(ItemKindFlags.FillerCapable), StringComparer.Ordinal).Any()
                ? new(StatusCodes.Status400BadRequest, BadRequestCode, "A clips library cannot receive imported history.",
                    ProblemText.Of("problems.request.invalid.import_library_clips"))
                : new(StatusCodes.Status400BadRequest, BadRequestCode, "A library without listed titles cannot receive imported history.",
                    ProblemText.Of("problems.request.invalid.import_library_no_history"));
        }
        var existing = await db.ImportSourceLibraries.Where(l => l.ImportSourceId == sourceId).ToListAsync(cancellationToken).ConfigureAwait(false);
        db.ImportSourceLibraries.RemoveRange(existing.Where(e => !libraries.Any(l => l.SourceLibraryKey == e.SourceLibraryKey)));
        foreach (var library in libraries)
        {
            // Schlüssel ist (Quelle, Quell-Bibliothek): eine vorhandene Zeile bekommt nur die neue Bibliothek.
            if (existing.FirstOrDefault(e => e.SourceLibraryKey == library.SourceLibraryKey) is { } row)
                row.LibraryId = library.LibraryId;
            else
                db.ImportSourceLibraries.Add(new ImportSourceLibrary { ImportSourceId = sourceId, SourceLibraryKey = library.SourceLibraryKey, LibraryId = library.LibraryId });
        }
        return null;
    }

    private sealed record Mappings(string Json);

    /// <summary>
    /// Pfad-Mapping prüfen: <c>From</c> = Pfad der Quelle (roh, normalisiert beim Lesen über <c>SourcePaths.NormalizeMappings</c>),
    /// <c>To</c> = absoluter Snugshelf-Pfad, jeder Quellpfad einmal, höchstens <see cref="MaxPathMappings"/>.
    /// </summary>
    private static Mappings? MappingsJson(IReadOnlyList<PathMapping> input)
    {
        var mappings = new List<PathMapping>();
        foreach (var mapping in input)
        {
            var from = mapping?.From?.Trim();
            var to = mapping?.To?.Trim();
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || !to.StartsWith('/') || from.Length > 1000 || to.Length > 1000)
                return null;
            if (mappings.Any(m => string.Equals(m.From, from, StringComparison.Ordinal)))
                return null;
            mappings.Add(new PathMapping(from, to));
        }
        return mappings.Count > MaxPathMappings ? null : new Mappings(JsonSerializer.Serialize(mappings, Json));
    }

    private static ImportResult<T>? InstanceProblem<T>(SourceInstanceCheck check)
        where T : class => check switch
        {
            SourceInstanceCheck.Mismatch => Fail<T>(StatusCodes.Status409Conflict, ImportErrors.SourceInstanceMismatch,
                "Another server answers at this URL. Confirm with acceptNewInstance after a move of the source server."),
            SourceInstanceCheck.Exists => Fail<T>(StatusCodes.Status409Conflict, ImportErrors.SourceExists, "Another source already belongs to this server."),
            SourceInstanceCheck.Archived => Fail<T>(StatusCodes.Status409Conflict, ImportErrors.SourceArchived, "An archived source belongs to this server.",
                ProblemText.Of("problems.import.source_archived.same_server")),
            _ => null,
        };

    private static string? Name(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        return trimmed.Length is 0 or > MaxNameLength ? null : trimmed;
    }

    private static Uri? ParseUrl(string? url)
    {
        var text = url?.Trim() ?? string.Empty;
        return text.Length <= 2000 && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            && string.IsNullOrEmpty(uri.UserInfo) ? uri : null;
    }

    private static string? Token(string? token) => string.IsNullOrWhiteSpace(token) ? null : token.Trim();

    private static string? CheckAgeHours(int? hours) =>
        hours is { } h && (h < MinImportAgeHours || h > MaxImportAgeHours) ? $"maxImportAgeHours is {MinImportAgeHours} to {MaxImportAgeHours}." : null;

    private static ProblemText AgeHoursText => ProblemText.Of("problems.request.invalid.import_age_hours", ("min", MinImportAgeHours), ("max", MaxImportAgeHours));

    /// <summary>
    /// The admin wording of a source outage the test, accounts and invitation calls answer; the defaults of these codes
    /// carry the user wording of the self-import. An addon-coded outage keeps its addon text (D168).
    /// </summary>
    private static ProblemText? AdminSourceText(string code) => code switch
    {
        ImportErrors.SourceUnreachable => ProblemText.Of("problems.import.source_unreachable.admin"),
        ImportErrors.SourceUnauthorized => ProblemText.Of("problems.import.source_unauthorized.admin"),
        ImportErrors.SourceBadResponse => ProblemText.Of("problems.import.source_bad_response.admin"),
        ImportErrors.SourceFailed => ProblemText.Of("problems.import.source_failed.admin"),
        _ => null,
    };

    private static ImportResult<T> Fail<T>(int status, string code, string message, ProblemText? text = null)
        where T : class => ImportResult<T>.Fail(status, code, message, text);

    private static Failure UnavailableFailure(string type) =>
        new(StatusCodes.Status409Conflict, ImportErrors.SourceTypeUnavailable, $"The import source type '{type}' is not available: its addon is disabled or missing.",
            ProblemText.Of("problems.import.source_type_unavailable.admin"));

    private static ImportResult<T> Unavailable<T>(string type)
        where T : class
    {
        var failure = UnavailableFailure(type);
        return Fail<T>(failure.Status, failure.Code, failure.Message, failure.Text);
    }

    private static ImportResult<T> NotFound<T>()
        where T : class => Fail<T>(StatusCodes.Status404NotFound, ImportErrors.SourceNotFound, "Import source not found.");

    private static ImportResult<T> BadName<T>()
        where T : class => Fail<T>(StatusCodes.Status400BadRequest, ImportErrors.NameInvalid, "The name needs 1 to 200 characters.",
            ProblemText.Of("problems.import.name_invalid.length", ("max", MaxNameLength)));

    private static ImportResult<T> BadUrl<T>()
        where T : class => Fail<T>(StatusCodes.Status400BadRequest, ImportErrors.UrlInvalid, "url is an absolute http(s) URL without credentials.");

    private static ImportResult<T> BadMappings<T>()
        where T : class => Fail<T>(StatusCodes.Status400BadRequest, ImportErrors.PathMappingInvalid,
            $"Each path mapping needs a source path (from) and an absolute Snugshelf path (to), every source path once, at most {MaxPathMappings}.",
            ProblemText.Of("problems.import.path_mapping_invalid.limit", ("max", MaxPathMappings)));
}

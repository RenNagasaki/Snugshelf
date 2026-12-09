using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Paths;
using Snugshelf.Core.Requests;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Integrations;
using Snugshelf.Data.Security;

namespace Snugshelf.Integrations.Arr;

/// <summary>Eine *arr-Instanz, wie <c>/integrations/arr</c> sie zeigt. Der API-Key verlässt den Server nie, das Secret nur beim Erzeugen.</summary>
public sealed record ArrInstanceView(
    Guid Id,
    ArrKind Kind,
    string Name,
    string BaseUrl,
    IReadOnlyList<PathMapping> PathMappings,
    bool RemoveEntryAfterDelete,
    bool HasWebhookSecret,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ArrRequestTargetView> Targets);

/// <summary>
/// A request target as <c>/integrations/arr</c> shows it (D145). Radarr fields are <c>null</c> on Sonarr targets and the
/// other way round. <see cref="Warnings"/> holds codes such as <c>arr.target_root_outside_libraries</c>.
/// </summary>
public sealed record ArrRequestTargetView(
    Guid Id,
    Guid InstanceId,
    ArrKind Kind,
    string Name,
    bool Is4K,
    bool IsDefault,
    int QualityProfileId,
    string RootFolderPath,
    IReadOnlyList<int> Tags,
    ArrMinimumAvailability? MinimumAvailability,
    ArrSeriesType? SeriesType,
    bool? SeasonFolders,
    int? AnimeQualityProfileId,
    string? AnimeRootFolderPath,
    IReadOnlyList<int> AnimeTags,
    bool SearchOnAdd,
    long Version,
    IReadOnlyList<string> Warnings,
    DateTimeOffset CreatedAt,
    bool TagRequestsWithUser = false);

/// <summary>
/// Input for creating and changing a request target. Omitted Radarr/Sonarr fields take their defaults (<c>released</c>,
/// <c>standard</c>, season folders and search on add on). <see cref="Version"/> is required on change.
/// </summary>
public sealed record ArrRequestTargetInput(
    string? Name,
    bool? Is4K,
    bool? IsDefault,
    int? QualityProfileId,
    string? RootFolderPath,
    IReadOnlyList<int>? Tags,
    ArrMinimumAvailability? MinimumAvailability,
    ArrSeriesType? SeriesType,
    bool? SeasonFolders,
    int? AnimeQualityProfileId,
    string? AnimeRootFolderPath,
    IReadOnlyList<int>? AnimeTags,
    bool? SearchOnAdd,
    long? Version,
    bool? TagRequestsWithUser = null);

/// <summary>Per library with a handler kind: the instances that cover it (D145, <c>GET /integrations/arr/libraries</c>).</summary>
public sealed record ArrLibraryCoverageView(Guid LibraryId, ArrKind? Kind, IReadOnlyList<Guid> InstanceIds, bool Complete);

/// <summary>
/// Eingabe für Anlegen und Ändern. <see cref="Kind"/> ist nach dem Anlegen fest. <see cref="ApiKey"/> leer beim Ändern =
/// unverändert. <see cref="PathMappings"/> ist die vollständige Liste (<c>From</c> = *arr-Pfad, <c>To</c> = Snugshelf-Pfad).
/// </summary>
public sealed record ArrInstanceInput(
    ArrKind? Kind,
    string? Name,
    string? BaseUrl,
    string? ApiKey,
    IReadOnlyList<PathMapping>? PathMappings,
    bool? RemoveEntryAfterDelete);

/// <summary>Antwort beim Anlegen: das Webhook-Secret im Klartext, nur dieses eine Mal (Passwort im Webhook-Connector von *arr).</summary>
public sealed record ArrInstanceCreated(ArrInstanceView Instance, string WebhookSecret);

/// <summary>Neu erzeugtes Webhook-Secret, nur in dieser Antwort im Klartext.</summary>
public sealed record ArrWebhookSecret(string WebhookSecret);

/// <summary>Ergebnis von <c>POST /integrations/arr/{id}/test</c>. Ein Fehler der Gegenseite ist kein Fehler der Anfrage (200 mit <see cref="Code"/>).</summary>
public sealed record ArrTestResult(
    bool Success,
    string? Code,
    string? Message,
    string? AppName,
    string? Version,
    IReadOnlyList<ArrTestRootFolder> RootFolders,
    IReadOnlyList<ArrTestQualityProfile> QualityProfiles,
    IReadOnlyList<ArrTestTag> Tags,
    ArrOwnershipSummary? Ownership);

public sealed record ArrTestQualityProfile(int Id, string Name);

public sealed record ArrTestTag(int Id, string Label);

/// <summary>
/// From one bulk call: all entries, those whose mapped path lies under a library folder of the instance kind, and those
/// without a fitting path mapping.
/// </summary>
public sealed record ArrOwnershipSummary(int Entries, int UnderLibraries, int Unmapped);

/// <summary>Root-Folder der Instanz, über das Pfad-Mapping abgebildet: <see cref="LocalExists"/> zeigt, ob das Mapping stimmt.</summary>
public sealed record ArrTestRootFolder(string Path, bool Accessible, string? LocalPath, bool LocalExists);

public sealed record ArrResult<T>(T? Value, int Status, string? Code = null, string? Message = null)
    where T : class
{
    public static ArrResult<T> Fail(int status, string code, string message) => new(null, status, code, message);
}

/// <summary>
/// <summary>
/// *arr-Instanzen anlegen, ändern, löschen, testen (ARCHITECTURE §7 „Integrationen“, D20). Nur für Admins, die Endpunkte
/// prüfen die Rolle. Die URL setzt nur ein Admin und darf intern sein (ARCHITECTURE §5 SSRF).
/// <para>
/// D145: request targets per instance, library coverage through <see cref="IArrOwnership"/>, and the
/// <see cref="IArrInstanceChangeParticipant"/>s on create, update and delete. Their lock keys are taken in
/// <see cref="JobLockKeys"/> order with <see cref="IJobLock.TryAcquireAsync"/> before the transaction (taken: 409
/// <see cref="CleanupErrors.RunInProgress"/>) and held until after the commit, like <c>ItemPurger</c>.
/// A committed target create, update or delete asks for a library sync run (<see cref="IArrLibrarySync"/>, D148).
/// </para>
/// </summary>
public sealed class ArrInstanceService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ArrSecrets secrets,
    ArrApi api,
    Core.Paths.IPathMapper mapper,
    TimeProvider time,
    ArrInstanceConnections connections,
    ArrLibraryFolders libraries,
    ArrEntryLoader loader,
    IArrOwnership ownership,
    IEnumerable<IArrInstanceChangeParticipant> participants,
    IJobLock locks,
    IArrLibrarySync librarySync)
{
    public const int MaxPathMappings = 50;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IReadOnlyList<IArrInstanceChangeParticipant> _participants = [.. participants];

    public async Task<IReadOnlyList<ArrInstanceView>> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instances = await db.ArrInstances.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var targets = await TargetsAsync(db, instances, cancellationToken).ConfigureAwait(false);
        return [.. instances.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id).Select(i => View(i, targets))];
    }

    public async Task<ArrInstanceView?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await db.ArrInstances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        return instance is null ? null : View(instance, await TargetsAsync(db, [instance], cancellationToken).ConfigureAwait(false));
    }

    public async Task<ArrResult<ArrInstanceCreated>> CreateAsync(ArrInstanceInput input, Guid actorId, string? ip, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Kind is not { } kind || !Enum.IsDefined(kind))
            return ArrResult<ArrInstanceCreated>.Fail(StatusCodes.Status400BadRequest, ArrErrors.KindInvalid, "kind is sonarr or radarr.");
        if (string.IsNullOrWhiteSpace(input.ApiKey))
            return ArrResult<ArrInstanceCreated>.Fail(StatusCodes.Status400BadRequest, ArrErrors.ApiKeyRequired, "An API key is required.");
        var secret = ArrSecrets.NewWebhookSecret();
        var instance = new ArrInstance
        {
            Kind = kind,
            Name = string.Empty,
            BaseUrl = string.Empty,
            ApiKeyEncrypted = string.Empty,
            WebhookSecretHash = ArrSecrets.HashWebhookSecret(secret),
            CreatedAt = time.GetUtcNow(),
        };
        if (Apply(instance, input) is { } error)
            return ArrResult<ArrInstanceCreated>.Fail(StatusCodes.Status400BadRequest, error.Code, error.Message);

        var change = new ArrInstanceChange(ArrInstanceChangeKind.Created, instance.Id, kind);
        var held = await TakeParticipantLocksAsync(change, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return RunInProgress<ArrInstanceCreated>();
        await using (held)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            db.ArrInstances.Add(instance);
            AuditSecretIssued(db, instance.Id, renewed: false, actorId, ip);
            if (await ApplyParticipantsAsync(db, change, cancellationToken).ConfigureAwait(false) is { } refused)
                return Refused<ArrInstanceCreated>(refused);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        var view = View(instance, new Dictionary<Guid, List<ArrRequestTargetView>>());
        return new ArrResult<ArrInstanceCreated>(new ArrInstanceCreated(view, secret), StatusCodes.Status201Created);
    }

    public async Task<ArrResult<ArrInstanceView>> UpdateAsync(Guid id, ArrInstanceInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await db.ArrInstances.SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        if (instance is null)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status404NotFound, ArrErrors.NotFound, "*arr instance not found.");
        if (input.Kind is { } kind && kind != instance.Kind)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status400BadRequest, ArrErrors.KindInvalid, "The kind of an instance cannot change.");
        var (baseUrl, mappings, removeEntry) = (instance.BaseUrl, instance.PathMappings, instance.RemoveEntryAfterDelete);
        if (Apply(instance, input) is { } error)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status400BadRequest, error.Code, error.Message);

        var change = new ArrInstanceChange(ArrInstanceChangeKind.Updated, id, instance.Kind,
            BaseUrlChanged: !string.Equals(baseUrl, instance.BaseUrl, StringComparison.Ordinal),
            PathMappingsChanged: !string.Equals(mappings, instance.PathMappings, StringComparison.Ordinal),
            RemoveEntryAfterDeleteChanged: removeEntry != instance.RemoveEntryAfterDelete);
        var held = await TakeParticipantLocksAsync(change, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return RunInProgress<ArrInstanceView>();
        await using (held)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (await ApplyParticipantsAsync(db, change, cancellationToken).ConfigureAwait(false) is { } refused)
                return Refused<ArrInstanceView>(refused);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        if (change.AffectsOwnership)
            librarySync.Trigger();
        var view = View(instance, await TargetsAsync(db, [instance], cancellationToken).ConfigureAwait(false));
        return new ArrResult<ArrInstanceView>(view, StatusCodes.Status200OK);
    }

    /// <summary>
    /// Löscht eine Instanz samt ihren Request-Targets (FK <c>CASCADE</c>). Offene Unmonitor-Pflichten → 409
    /// <see cref="ArrErrors.UnmonitorPending"/>. Libraries no longer point to an instance (D145); a participant may refuse
    /// (e.g. <see cref="ArrErrors.InstanceBusy"/>).
    /// </summary>
    public async Task<ArrResult<ArrInstanceView>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await db.ArrInstances.SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        if (instance is null)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status404NotFound, ArrErrors.NotFound, "*arr instance not found.");
        var pending = await db.ArrUnmonitorPending.CountAsync(a => a.ArrInstanceId == id, cancellationToken).ConfigureAwait(false);
        if (pending > 0)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status409Conflict, ArrErrors.UnmonitorPending,
                $"{pending} items deleted through this instance still have to be unmonitored. Wait for the next cleanup run or fix the connection.");
        var view = View(instance, await TargetsAsync(db, [instance], cancellationToken).ConfigureAwait(false));

        var change = new ArrInstanceChange(ArrInstanceChangeKind.Deleted, id, instance.Kind);
        var held = await TakeParticipantLocksAsync(change, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return RunInProgress<ArrInstanceView>();
        await using (held)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (await ApplyParticipantsAsync(db, change, cancellationToken).ConfigureAwait(false) is { } refused)
                return Refused<ArrInstanceView>(refused);
            db.ArrInstances.Remove(instance);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        return new ArrResult<ArrInstanceView>(view, StatusCodes.Status200OK);
    }

    /// <summary>Neues Webhook-Secret, das alte gilt sofort nicht mehr. Audit in derselben Transaktion (CLAUDE.md T10).</summary>
    public async Task<ArrResult<ArrWebhookSecret>> RenewWebhookSecretAsync(Guid id, Guid actorId, string? ip, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await db.ArrInstances.SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        if (instance is null)
            return ArrResult<ArrWebhookSecret>.Fail(StatusCodes.Status404NotFound, ArrErrors.NotFound, "*arr instance not found.");
        var secret = ArrSecrets.NewWebhookSecret();
        instance.WebhookSecretHash = ArrSecrets.HashWebhookSecret(secret);
        AuditSecretIssued(db, instance.Id, renewed: true, actorId, ip);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ArrResult<ArrWebhookSecret>(new ArrWebhookSecret(secret), StatusCodes.Status200OK);
    }

    /// <summary>Ein ausgegebenes Webhook-Secret gewährt Zugang zu <c>/hooks/arr/{id}</c>, deshalb ein Audit-Eintrag.</summary>
    private void AuditSecretIssued(SnugshelfDbContext db, Guid instanceId, bool renewed, Guid actorId, string? ip) =>
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.ArrWebhookSecretIssued,
            new JsonObject { ["arrInstanceId"] = instanceId.ToString(), ["renewed"] = renewed }, ActorId: actorId, Ip: ip), time.GetUtcNow());

    /// <summary>
    /// Verbindungstest: Status (Name, Version, passt die Art?) und Root-Folder samt abgebildetem lokalen Pfad. Since D145 also
    /// quality profiles, tags and the ownership summary of one bulk call (entries, placed under a library folder of the
    /// kind, unmapped).
    /// </summary>
    public async Task<ArrResult<ArrTestResult>> TestAsync(Guid id, CancellationToken cancellationToken)
    {
        ArrInstance? row;
        IReadOnlyList<ArrKindLibrary> all;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            row = await db.ArrInstances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
            if (row is null)
                return ArrResult<ArrTestResult>.Fail(StatusCodes.Status404NotFound, ArrErrors.NotFound, "*arr instance not found.");
            all = await libraries.LoadAsync(db, cancellationToken).ConfigureAwait(false);
        }
        var instance = connections.Connect(row);
        if (instance.Connection is not { } connection)
            return Ok(new ArrTestResult(false, ArrErrors.ApiKeyUnreadable, "The stored API key cannot be decrypted. Enter it again.", null, null, [], [], [], null));
        ArrSystemStatus status;
        try
        {
            status = await api.GetStatusAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (ArrApiException e)
        {
            return Ok(new ArrTestResult(false, e.Code, e.Message, null, null, [], [], [], null));
        }
        var expected = row.Kind.ToString();
        if (!string.Equals(status.AppName, expected, StringComparison.OrdinalIgnoreCase))
            return Ok(new ArrTestResult(false, ArrErrors.KindMismatch, $"The instance is {status.AppName ?? "unknown"}, not {expected}.", status.AppName, status.Version, [], [], [], null));
        List<ArrRootFolder> roots;
        List<ArrQualityProfile> profiles;
        List<ArrTag> tags;
        try
        {
            roots = await api.GetRootFoldersAsync(connection, cancellationToken).ConfigureAwait(false);
            profiles = await api.GetQualityProfilesAsync(connection, cancellationToken).ConfigureAwait(false);
            tags = await api.GetTagsAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (ArrApiException e)
        {
            return Ok(new ArrTestResult(false, e.Code, e.Message, status.AppName, status.Version, [], [], [], null));
        }
        var folders = roots.Where(r => !string.IsNullOrEmpty(r.Path)).Select(r =>
        {
            var local = mapper.ToLocal(r.Path!, instance.Mappings);
            return new ArrTestRootFolder(r.Path!, r.Accessible, local, local is not null && Directory.Exists(local));
        }).ToList();
        List<ArrTestQualityProfile> profileViews = [.. profiles.Select(p => new ArrTestQualityProfile(p.Id, p.Name ?? string.Empty)).OrderBy(p => p.Id)];
        List<ArrTestTag> tagViews = [.. tags.Select(t => new ArrTestTag(t.Id, t.Label ?? string.Empty)).OrderBy(t => t.Id)];

        var loaded = await loader.LoadAsync(instance, ArrLibraryFolders.FoldersOf(all, row.Kind), cancellationToken).ConfigureAwait(false);
        if (loaded.State != ArrInstanceState.Ok)
            return Ok(new ArrTestResult(false, loaded.Code, "The instance did not list its entries.", status.AppName, status.Version, folders, profileViews, tagViews, null));
        var placed = loaded.Entries.Count(e => e.LocalPath is not null);
        var summary = new ArrOwnershipSummary(loaded.Entries.Count, placed, loaded.Entries.Count - placed);
        return Ok(new ArrTestResult(true, null, null, status.AppName, status.Version, folders, profileViews, tagViews, summary));

        static ArrResult<ArrTestResult> Ok(ArrTestResult result) => new(result, StatusCodes.Status200OK);
    }

    /// <summary>Instanz, deren Webhook-Secret passt, sonst <c>null</c> (auch bei unbekannter ID, damit die Antwort nichts verrät).</summary>
    public async Task<ArrInstance?> VerifyWebhookSecretAsync(Guid id, string? secret, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await db.ArrInstances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        var matches = ArrSecrets.WebhookSecretMatches(instance?.WebhookSecretHash, secret);
        return matches ? instance : null;
    }

    /// <summary>Instance with its connection (<c>null</c> when the key is unreadable) and mappings.</summary>
    public async Task<ArrInstanceConnection?> LoadConnectionAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await db.ArrInstances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        return instance is null ? null : connections.Connect(instance);
    }

    public static IReadOnlyList<PathMapping> ReadMappings(string json) =>
        JsonSerializer.Deserialize<List<PathMapping>>(json, Json) ?? [];

    private (string Code, string Message)? Apply(ArrInstance instance, ArrInstanceInput input)
    {
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > 200)
            return (ArrErrors.NameInvalid, "The name needs 1 to 200 characters.");

        var url = input.BaseUrl?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !string.IsNullOrEmpty(uri.UserInfo) || url.Length > 2000)
            return (ArrErrors.UrlInvalid, "baseUrl is an absolute http(s) URL without query, fragment or credentials, e.g. http://sonarr:8989.");

        var mappings = new List<PathMapping>();
        foreach (var mapping in input.PathMappings ?? [])
        {
            var from = mapping?.From is { } f ? ArrPaths.TrimEnd(f) : string.Empty;
            var to = mapping?.To is { } t ? ArrPaths.NormalizeLocal(t) : null;
            if (from.Length == 0 || (!from.StartsWith('/') && !ArrPaths.IsWindows(from)) || to is null)
                return (ArrErrors.PathMappingInvalid, "Each path mapping needs an absolute *arr path (from) and an absolute Snugshelf path (to).");
            if (mappings.Any(m => m.From == from))
                return (ArrErrors.PathMappingInvalid, $"The *arr path '{from}' is mapped twice.");
            mappings.Add(new PathMapping(from, to));
        }
        if (mappings.Count > MaxPathMappings)
            return (ArrErrors.PathMappingInvalid, $"At most {MaxPathMappings} path mappings.");
        var serialized = JsonSerializer.Serialize(mappings, Json);
        if (serialized.Length > 8000)
            return (ArrErrors.PathMappingInvalid, "The path mappings are too long.");

        if (!string.IsNullOrWhiteSpace(input.ApiKey))
        {
            if (input.ApiKey.Trim().Length > 200)
                return (ArrErrors.ApiKeyRequired, "The API key is too long.");
            instance.ApiKeyEncrypted = secrets.ProtectApiKey(input.ApiKey.Trim());
        }

        instance.Name = name;
        instance.BaseUrl = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        instance.PathMappings = serialized;
        if (input.RemoveEntryAfterDelete is { } remove)
            instance.RemoveEntryAfterDelete = remove;
        return null;
    }

    /// <summary>
    /// The keys of every participant, sorted by <see cref="JobLockKeys.Compare"/>, each taken without waiting. <c>null</c>
    /// when one is taken (the ones already held are released). A change that does not affect ownership takes none.
    /// </summary>
    private async Task<HeldLocks?> TakeParticipantLocksAsync(ArrInstanceChange change, CancellationToken cancellationToken)
    {
        var held = new HeldLocks();
        if (!change.AffectsOwnership)
            return held;
        var keys = _participants.SelectMany(p => p.LockKeys(change)).Distinct(StringComparer.Ordinal).ToList();
        keys.Sort(JobLockKeys.Compare);
        try
        {
            foreach (var key in keys)
            {
                if (await locks.TryAcquireAsync(key, cancellationToken).ConfigureAwait(false) is not { } handle)
                {
                    await held.DisposeAsync().ConfigureAwait(false);
                    return null;
                }
                held.Add(handle);
            }
        }
        catch
        {
            await held.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        return held;
    }

    private async Task<string?> ApplyParticipantsAsync(SnugshelfDbContext db, ArrInstanceChange change, CancellationToken cancellationToken)
    {
        if (!change.AffectsOwnership)
            return null;
        var now = time.GetUtcNow();
        foreach (var participant in _participants)
        {
            if (await participant.ApplyAsync(db, change, now, cancellationToken).ConfigureAwait(false) is { } code)
                return code;
        }
        return null;
    }

    private static ArrResult<T> RunInProgress<T>()
        where T : class =>
        ArrResult<T>.Fail(StatusCodes.Status409Conflict, CleanupErrors.RunInProgress, "A cleanup run is in progress. Try again when it has finished.");

    private static ArrResult<T> Refused<T>(string code)
        where T : class =>
        ArrResult<T>.Fail(StatusCodes.Status409Conflict, code, "The change was refused because the instance is in use.");

    /// <summary>Held lock handles, released in reverse order.</summary>
    private sealed class HeldLocks : IAsyncDisposable
    {
        private readonly List<IAsyncDisposable> handles = [];

        public void Add(IAsyncDisposable handle) => handles.Add(handle);

        public async ValueTask DisposeAsync()
        {
            for (var i = handles.Count - 1; i >= 0; i--)
                await handles[i].DisposeAsync().ConfigureAwait(false);
            handles.Clear();
        }
    }

    public async Task<ArrResult<IReadOnlyList<ArrLibraryCoverageView>>> ListLibraryCoverageAsync(CancellationToken cancellationToken)
    {
        var coverage = await ownership.GetLibraryCoverageAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ArrLibraryCoverageView> views = [.. coverage.Select(c => new ArrLibraryCoverageView(c.LibraryId, c.Kind, c.InstanceIds, c.Complete))];
        return new ArrResult<IReadOnlyList<ArrLibraryCoverageView>>(views, StatusCodes.Status200OK);
    }

    public async Task<ArrResult<ArrRequestTargetView>> CreateTargetAsync(Guid instanceId, ArrRequestTargetInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await db.ArrInstances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == instanceId, cancellationToken).ConfigureAwait(false);
        if (instance is null)
            return ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status404NotFound, ArrErrors.NotFound, "*arr instance not found.");
        var target = new ArrRequestTarget
        {
            ArrInstanceId = instance.Id,
            Kind = instance.Kind,
            Name = string.Empty,
            RootFolderPath = string.Empty,
            CreatedAt = time.GetUtcNow(),
        };
        if (await ApplyTargetAsync(db, instance, target, input, cancellationToken).ConfigureAwait(false) is { } refused)
            return refused;
        db.ArrRequestTargets.Add(target);
        if (await SaveTargetAsync(db, target, cancellationToken).ConfigureAwait(false) is { } failed)
            return failed;
        librarySync.Trigger();
        return new ArrResult<ArrRequestTargetView>(await TargetViewAsync(db, instance, target, cancellationToken).ConfigureAwait(false),
            StatusCodes.Status201Created);
    }

    public async Task<ArrResult<ArrRequestTargetView>> UpdateTargetAsync(Guid targetId, ArrRequestTargetInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var target = await db.ArrRequestTargets.SingleOrDefaultAsync(t => t.Id == targetId, cancellationToken).ConfigureAwait(false);
        if (target is null)
            return TargetNotFound();
        if (input.Version is not { } version)
            return ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status400BadRequest, ArrErrors.TargetFieldInvalid, "version is required.");
        if (version != target.Version)
            return VersionConflict();
        db.Entry(target).Property(t => t.Version).OriginalValue = version;
        var instance = await db.ArrInstances.AsNoTracking().SingleAsync(i => i.Id == target.ArrInstanceId, cancellationToken).ConfigureAwait(false);
        if (await ApplyTargetAsync(db, instance, target, input, cancellationToken).ConfigureAwait(false) is { } refused)
            return refused;
        if (await SaveTargetAsync(db, target, cancellationToken).ConfigureAwait(false) is { } failed)
            return failed;
        librarySync.Trigger();
        return new ArrResult<ArrRequestTargetView>(await TargetViewAsync(db, instance, target, cancellationToken).ConfigureAwait(false),
            StatusCodes.Status200OK);
    }

    public async Task<ArrResult<ArrRequestTargetView>> DeleteTargetAsync(Guid targetId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var target = await db.ArrRequestTargets.SingleOrDefaultAsync(t => t.Id == targetId, cancellationToken).ConfigureAwait(false);
        if (target is null)
            return TargetNotFound();
        var view = TargetView(target, []);
        db.ArrRequestTargets.Remove(target);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        librarySync.Trigger();
        return new ArrResult<ArrRequestTargetView>(view, StatusCodes.Status200OK);
    }

    /// <summary>
    /// Validates <paramref name="input"/> (name, fields of the kind, then live against the instance: profiles, root folders,
    /// tags, the anime ones too) and writes it into <paramref name="target"/>. Omitted values take their defaults.
    /// </summary>
    private async Task<ArrResult<ArrRequestTargetView>?> ApplyTargetAsync(
        SnugshelfDbContext db, ArrInstance instance, ArrRequestTarget target, ArrRequestTargetInput input, CancellationToken cancellationToken)
    {
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > ArrRequestTarget.MaxNameLength)
            return Invalid(ArrErrors.TargetNameInvalid, $"The name needs 1 to {ArrRequestTarget.MaxNameLength} characters.");
        var radarr = instance.Kind == ArrKind.Radarr;
        var foreign = radarr
            ? input.SeriesType is not null || input.SeasonFolders is not null || input.AnimeQualityProfileId is not null
                || input.AnimeRootFolderPath is not null || input.AnimeTags is { Count: > 0 }
            : input.MinimumAvailability is not null;
        if (foreign)
            return Invalid(ArrErrors.TargetFieldInvalid, radarr ? "Sonarr fields do not fit a Radarr instance." : "minimumAvailability is a Radarr field.");
        if ((input.MinimumAvailability is { } availability && !Enum.IsDefined(availability)) || (input.SeriesType is { } type && !Enum.IsDefined(type)))
            return Invalid(ArrErrors.TargetFieldInvalid, "Unknown minimumAvailability or seriesType.");
        if (input.QualityProfileId is not { } profileId)
            return Invalid(ArrErrors.TargetProfileInvalid, "qualityProfileId is required.");
        if (string.IsNullOrWhiteSpace(input.RootFolderPath) || input.RootFolderPath.Length > ArrRequestTarget.MaxRootFolderLength
            || input.AnimeRootFolderPath is { Length: > ArrRequestTarget.MaxRootFolderLength })
            return Invalid(ArrErrors.TargetRootInvalid, "rootFolderPath is required.");
        if (await db.ArrRequestTargets.AnyAsync(t => t.ArrInstanceId == instance.Id && t.Name == name && t.Id != target.Id, cancellationToken)
            .ConfigureAwait(false))
            return Invalid(ArrErrors.TargetNameTaken, "Another target of this instance has this name.");

        if (connections.Connect(instance).Connection is not { } connection)
            return ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status502BadGateway, ArrErrors.ApiKeyUnreadable,
                "The stored API key cannot be decrypted. Enter it again.");
        List<ArrQualityProfile> profiles;
        List<ArrRootFolder> roots;
        List<ArrTag> tags;
        try
        {
            profiles = await api.GetQualityProfilesAsync(connection, cancellationToken).ConfigureAwait(false);
            roots = await api.GetRootFoldersAsync(connection, cancellationToken).ConfigureAwait(false);
            tags = await api.GetTagsAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (ArrApiException e)
        {
            return ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status502BadGateway, e.Code, e.Message);
        }

        if (!profiles.Any(p => p.Id == profileId) || (input.AnimeQualityProfileId is { } animeProfile && !profiles.Any(p => p.Id == animeProfile)))
            return Invalid(ArrErrors.TargetProfileInvalid, "The quality profile does not exist on the instance.");
        var root = KnownRoot(roots, input.RootFolderPath);
        var animeRoot = input.AnimeRootFolderPath is null ? null : KnownRoot(roots, input.AnimeRootFolderPath);
        if (root is null || (input.AnimeRootFolderPath is not null && animeRoot is null))
            return Invalid(ArrErrors.TargetRootInvalid, "The root folder does not exist on the instance.");
        var known = tags.Select(t => t.Id).ToHashSet();
        if ((input.Tags ?? []).Any(t => !known.Contains(t)) || (input.AnimeTags ?? []).Any(t => !known.Contains(t)))
            return Invalid(ArrErrors.TargetTagInvalid, "A tag does not exist on the instance.");

        target.Name = name;
        target.Is4K = input.Is4K ?? false;
        target.IsDefault = input.IsDefault ?? false;
        target.QualityProfileId = profileId;
        target.RootFolderPath = root;
        target.Tags = [.. (input.Tags ?? []).Distinct().Order()];
        target.SearchOnAdd = input.SearchOnAdd ?? true;
        target.TagRequestsWithUser = input.TagRequestsWithUser ?? false;
        target.MinimumAvailability = radarr ? input.MinimumAvailability ?? ArrMinimumAvailability.Released : null;
        target.SeriesType = radarr ? null : input.SeriesType ?? ArrSeriesType.Standard;
        target.SeasonFolders = radarr ? null : input.SeasonFolders ?? true;
        target.AnimeQualityProfileId = radarr ? null : input.AnimeQualityProfileId;
        target.AnimeRootFolderPath = radarr ? null : animeRoot;
        target.AnimeTags = radarr ? [] : [.. (input.AnimeTags ?? []).Distinct().Order()];
        return null;

        static ArrResult<ArrRequestTargetView> Invalid(string code, string message) =>
            ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status400BadRequest, code, message);
    }

    /// <summary>The root folder as the instance spells it, compared without trailing separators (Windows paths case-insensitive).</summary>
    private static string? KnownRoot(IEnumerable<ArrRootFolder> roots, string path)
    {
        var wanted = ArrPaths.TrimEnd(path);
        var comparison = ArrPaths.IsWindows(wanted) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return roots.Select(r => r.Path).FirstOrDefault(r => r is not null && string.Equals(ArrPaths.TrimEnd(r), wanted, comparison));
    }

    /// <summary>
    /// Saves in an explicit transaction. A new default first clears the previous default of the same (kind, quality) with
    /// <c>ExecuteUpdateAsync</c>, so the partial unique index never sees two; a parallel save that wins anyway gives 409.
    /// </summary>
    private static async Task<ArrResult<ArrRequestTargetView>?> SaveTargetAsync(SnugshelfDbContext db, ArrRequestTarget target, CancellationToken cancellationToken)
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (target.IsDefault)
            {
                await db.ArrRequestTargets
                    .Where(t => t.Kind == target.Kind && t.Is4K == target.Is4K && t.IsDefault && t.Id != target.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.IsDefault, false).SetProperty(t => t.Version, t => t.Version + 1), cancellationToken)
                    .ConfigureAwait(false);
            }
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return VersionConflict();
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await db.ArrRequestTargets.AnyAsync(t => t.ArrInstanceId == target.ArrInstanceId && t.Name == target.Name && t.Id != target.Id,
                cancellationToken).ConfigureAwait(false))
                return ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status400BadRequest, ArrErrors.TargetNameTaken,
                    "Another target of this instance has this name.");
            return ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status409Conflict, ArrErrors.TargetConflict,
                "Another default of this kind and quality was saved at the same time. Reload and try again.");
        }
    }

    private static ArrResult<ArrRequestTargetView> TargetNotFound() =>
        ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status404NotFound, ArrErrors.TargetNotFound, "Request target not found.");

    private static ArrResult<ArrRequestTargetView> VersionConflict() =>
        ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status409Conflict, ArrErrors.VersionConflict, "The target was changed in the meantime.");

    private async Task<ArrRequestTargetView> TargetViewAsync(SnugshelfDbContext db, ArrInstance instance, ArrRequestTarget target, CancellationToken cancellationToken)
    {
        var all = await libraries.LoadAsync(db, cancellationToken).ConfigureAwait(false);
        return TargetView(target, Warnings(target, ReadMappings(instance.PathMappings), ArrLibraryFolders.FoldersOf(all, instance.Kind)));
    }

    /// <summary><see cref="ArrErrors.TargetRootOutsideLibraries"/> when a mapped root folder lies under no library folder of the kind.</summary>
    private IReadOnlyList<string> Warnings(ArrRequestTarget target, IReadOnlyList<PathMapping> mappings, IReadOnlyList<string> folders)
    {
        var outside = new[] { target.RootFolderPath, target.AnimeRootFolderPath }.OfType<string>()
            .Any(root => mapper.ToLocal(root, mappings) is not { } local || !ArrLibraryFolders.IsUnderAny(local, folders));
        return outside ? [ArrErrors.TargetRootOutsideLibraries] : [];
    }

    /// <summary>Targets of <paramref name="instances"/> with warnings: standard before 4K, default first, then name.</summary>
    private async Task<Dictionary<Guid, List<ArrRequestTargetView>>> TargetsAsync(
        SnugshelfDbContext db, IReadOnlyList<ArrInstance> instances, CancellationToken cancellationToken)
    {
        var ids = instances.Select(i => i.Id).ToList();
        var rows = await db.ArrRequestTargets.AsNoTracking().Where(t => ids.Contains(t.ArrInstanceId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
            return [];
        var all = await libraries.LoadAsync(db, cancellationToken).ConfigureAwait(false);
        var byId = instances.ToDictionary(i => i.Id);
        return rows
            .OrderBy(t => t.Is4K).ThenByDescending(t => t.IsDefault).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id)
            .GroupBy(t => t.ArrInstanceId)
            .ToDictionary(group => group.Key, group =>
            {
                var instance = byId[group.Key];
                var mappings = ReadMappings(instance.PathMappings);
                var folders = ArrLibraryFolders.FoldersOf(all, instance.Kind);
                return group.Select(t => TargetView(t, Warnings(t, mappings, folders))).ToList();
            });
    }

    internal static ArrRequestTargetView TargetView(ArrRequestTarget target, IReadOnlyList<string> warnings) => new(
        target.Id,
        target.ArrInstanceId,
        target.Kind,
        target.Name,
        target.Is4K,
        target.IsDefault,
        target.QualityProfileId,
        target.RootFolderPath,
        [.. target.Tags],
        target.MinimumAvailability,
        target.SeriesType,
        target.SeasonFolders,
        target.AnimeQualityProfileId,
        target.AnimeRootFolderPath,
        [.. target.AnimeTags],
        target.SearchOnAdd,
        target.Version,
        warnings,
        target.CreatedAt,
        target.TagRequestsWithUser);

    private static ArrInstanceView View(ArrInstance instance, IReadOnlyDictionary<Guid, List<ArrRequestTargetView>> targets) => new(
        instance.Id,
        instance.Kind,
        instance.Name,
        instance.BaseUrl,
        ReadMappings(instance.PathMappings),
        instance.RemoveEntryAfterDelete,
        !string.IsNullOrEmpty(instance.WebhookSecretHash),
        instance.CreatedAt,
        targets.TryGetValue(instance.Id, out var list) ? list : []);
}

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Core.Paths;
using Snugshelf.Core.Problems;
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

/// <summary>An instance or target result for the endpoints; <see cref="Message"/> is the English <c>title</c>, <see cref="Text"/> the server text (D173).</summary>
public sealed record ArrResult<T>(T? Value, int Status, string? Code = null, string? Message = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
    where T : class
{
    public static ArrResult<T> Fail(int status, string code, string message) => new(null, status, code, message);

    public static ArrResult<T> Fail(int status, string code, string message, ProblemText text, IReadOnlyList<ProblemField>? fields = null) =>
        new(null, status, code, message, text, fields);
}

/// <summary>
/// <summary>
/// *arr-Instanzen anlegen, ändern, löschen, testen (ARCHITECTURE §7 „Integrationen“, D20). Nur für Admins, die Endpunkte
/// prüfen die Rolle. Die URL setzt nur ein Admin und darf intern sein (ARCHITECTURE §5 SSRF).
/// <para>
/// D145: request targets per instance, library coverage through <see cref="IArrOwnership"/>, and the
/// <see cref="IExternalServiceChangeParticipant"/>s on create, update and delete. Their lock keys are taken in
/// <see cref="JobLockKeys"/> order with <see cref="IJobLock.TryAcquireAsync"/> before the transaction (taken: 409
/// <see cref="CleanupErrors.RunInProgress"/>) and held until after the commit, like <c>ItemPurger</c>.
/// A committed target create, update or delete asks for a library sync run (<see cref="IHoldingsSync"/>, D148).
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
    ExternalServiceChanges changes,
    IHoldingsSync librarySync)
{
    public const int MaxPathMappings = 50;

    public const int MaxNameLength = 200;

    public const int MaxApiKeyLength = 200;

    /// <summary>Upper bound of the serialized path mappings (the length the old mapping column allowed).</summary>
    public const int MaxPathMappingsLength = 8000;

    /// <summary>The extension points of every *arr service: Sonarr and Radarr are request backend and media manager.</summary>
    public const string Points = ServicePoints.RequestBackend + "," + ServicePoints.MediaManager;

    public async Task<IReadOnlyList<ArrInstanceView>> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instances = await ArrServices.Of(db.ExternalServices.AsNoTracking()).ToListAsync(cancellationToken).ConfigureAwait(false);
        var targets = await TargetsAsync(db, instances, cancellationToken).ConfigureAwait(false);
        return [.. instances.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id).Select(i => View(i, targets))];
    }

    public async Task<ArrInstanceView?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await ArrServices.Of(db.ExternalServices.AsNoTracking()).SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        return instance is null ? null : View(instance, await TargetsAsync(db, [instance], cancellationToken).ConfigureAwait(false));
    }

    public async Task<ArrResult<ArrInstanceCreated>> CreateAsync(ArrInstanceInput input, Guid actorId, string? ip, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Kind is not { } kind || !Enum.IsDefined(kind))
            return ArrResult<ArrInstanceCreated>.Fail(StatusCodes.Status400BadRequest, ArrErrors.KindInvalid, "kind is sonarr or radarr.");
        if (string.IsNullOrWhiteSpace(input.ApiKey))
            return ArrResult<ArrInstanceCreated>.Fail(StatusCodes.Status400BadRequest, ArrErrors.ApiKeyRequired, "An API key is required.");
        var secret = ServiceWebhookSecrets.Issue();
        var instance = new ExternalService
        {
            AddonId = ArrAddon.AddonId,
            Kind = ArrKinds.ToKey(kind),
            Name = string.Empty,
            BaseUrl = string.Empty,
            SecretEncrypted = string.Empty,
            WebhookSecretHash = secret.Hash,
            Points = Points,
            CreatedAt = time.GetUtcNow(),
        };
        if (Apply(instance, input) is { } error)
            return ArrResult<ArrInstanceCreated>.Fail(StatusCodes.Status400BadRequest, error.Code, error.Message, error.Text);

        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var outcome = await changes.CommitAsync(db, Change(ExternalServiceChangeKind.Created, instance), context =>
            {
                context.ExternalServices.Add(instance);
                AuditSecretIssued(context, instance.Id, renewed: false, actorId, ip);
            }, cancellationToken).ConfigureAwait(false);
            if (Failed<ArrInstanceCreated>(outcome) is { } failed)
                return failed;
        }
        var view = View(instance, new Dictionary<Guid, List<ArrRequestTargetView>>());
        return new ArrResult<ArrInstanceCreated>(new ArrInstanceCreated(view, secret.Plain), StatusCodes.Status201Created);
    }

    public async Task<ArrResult<ArrInstanceView>> UpdateAsync(Guid id, ArrInstanceInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await ArrServices.Of(db.ExternalServices).SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        if (instance is null)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status404NotFound, ArrErrors.NotFound, "*arr instance not found.");
        if (input.Kind is { } kind && ArrKinds.ToKey(kind) != instance.Kind)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status400BadRequest, ArrErrors.KindInvalid, "The kind of an instance cannot change.",
                ProblemText.Of("problems.arr.kind_invalid.fixed"));
        var (baseUrl, settings) = (instance.BaseUrl, instance.Settings);
        if (Apply(instance, input) is { } error)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status400BadRequest, error.Code, error.Message, error.Text);

        var change = Change(ExternalServiceChangeKind.Updated, instance) with
        {
            BaseUrlChanged = !string.Equals(baseUrl, instance.BaseUrl, StringComparison.Ordinal),
            SettingsChanged = !ArrSettingsJson.ValueEquals<ArrServiceSettings>(settings, instance.Settings),
        };
        if (Failed<ArrInstanceView>(await changes.CommitAsync(db, change, null, cancellationToken).ConfigureAwait(false)) is { } failed)
            return failed;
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
        var instance = await ArrServices.Of(db.ExternalServices).SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        if (instance is null)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status404NotFound, ArrErrors.NotFound, "*arr instance not found.");
        var pending = await db.ExternalPendingActions.CountAsync(a => a.ServiceId == id, cancellationToken).ConfigureAwait(false);
        if (pending > 0)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status409Conflict, ArrErrors.UnmonitorPending,
                $"{pending} items deleted through this instance still have to be unmonitored. Wait for the next cleanup run or fix the connection.",
                ProblemText.Of("problems.arr.unmonitor_pending.count", ("count", pending)));
        var view = View(instance, await TargetsAsync(db, [instance], cancellationToken).ConfigureAwait(false));

        var outcome = await changes.CommitAsync(db, Change(ExternalServiceChangeKind.Deleted, instance),
            context => context.ExternalServices.Remove(instance), cancellationToken).ConfigureAwait(false);
        if (Failed<ArrInstanceView>(outcome) is { } failed)
            return failed;
        return new ArrResult<ArrInstanceView>(view, StatusCodes.Status200OK);
    }

    /// <summary>Neues Webhook-Secret, das alte gilt sofort nicht mehr. Audit in derselben Transaktion (CLAUDE.md T10).</summary>
    public async Task<ArrResult<ArrWebhookSecret>> RenewWebhookSecretAsync(Guid id, Guid actorId, string? ip, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await ArrServices.Of(db.ExternalServices).SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        if (instance is null)
            return ArrResult<ArrWebhookSecret>.Fail(StatusCodes.Status404NotFound, ArrErrors.NotFound, "*arr instance not found.");
        var secret = ServiceWebhookSecrets.Issue();
        instance.WebhookSecretHash = secret.Hash;
        AuditSecretIssued(db, instance.Id, renewed: true, actorId, ip);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ArrResult<ArrWebhookSecret>(new ArrWebhookSecret(secret.Plain), StatusCodes.Status200OK);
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
        ExternalService? row;
        IReadOnlyList<ArrKindLibrary> all;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            row = await ArrServices.Of(db.ExternalServices.AsNoTracking()).SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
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
        var expected = instance.Kind.ToString();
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

        var loaded = await loader.LoadAsync(instance, ArrLibraryFolders.FoldersOf(all, instance.Kind), cancellationToken).ConfigureAwait(false);
        if (loaded.State != ArrInstanceState.Ok)
            return Ok(new ArrTestResult(false, loaded.Code, "The instance did not list its entries.", status.AppName, status.Version, folders, profileViews, tagViews, null));
        var placed = loaded.Entries.Count(e => e.LocalPath is not null);
        var summary = new ArrOwnershipSummary(loaded.Entries.Count, placed, loaded.Entries.Count - placed);
        return Ok(new ArrTestResult(true, null, null, status.AppName, status.Version, folders, profileViews, tagViews, summary));

        static ArrResult<ArrTestResult> Ok(ArrTestResult result) => new(result, StatusCodes.Status200OK);
    }

    /// <summary>Instanz, deren Webhook-Secret passt, sonst <c>null</c> (auch bei unbekannter ID, damit die Antwort nichts verrät).</summary>
    public async Task<ExternalService?> VerifyWebhookSecretAsync(Guid id, string? secret, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await ArrServices.Of(db.ExternalServices.AsNoTracking()).SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        var matches = ServiceWebhookSecrets.Matches(instance?.WebhookSecretHash, secret);
        return matches ? instance : null;
    }

    /// <summary>Instance with its connection (<c>null</c> when the key is unreadable) and mappings.</summary>
    public async Task<ArrInstanceConnection?> LoadConnectionAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await ArrServices.Of(db.ExternalServices.AsNoTracking()).SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        return instance is null ? null : connections.Connect(instance);
    }

    private static ExternalServiceChange Change(ExternalServiceChangeKind change, ExternalService instance) =>
        new(change, instance.Id, instance.AddonId, instance.Kind, ExternalServiceChange.PointsOf(instance.Points),
            [ArrKinds.ContentOf(ArrKinds.Parse(instance.Kind))]);

    private (string Code, string Message, ProblemText Text)? Apply(ExternalService instance, ArrInstanceInput input)
    {
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaxNameLength)
            return (ArrErrors.NameInvalid, "The name needs 1 to 200 characters.", ProblemText.Of("problems.arr.name_invalid.length", ("max", MaxNameLength)));

        var url = input.BaseUrl?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !string.IsNullOrEmpty(uri.UserInfo) || url.Length > 2000)
            return (ArrErrors.UrlInvalid, "baseUrl is an absolute http(s) URL without query, fragment or credentials, e.g. http://sonarr:8989.",
                ProblemText.Of("problems.arr.url_invalid"));

        var mappings = new List<PathMapping>();
        foreach (var mapping in input.PathMappings ?? [])
        {
            var from = mapping?.From is { } f ? LocalPaths.TrimEnd(f) : string.Empty;
            var to = mapping?.To is { } t ? LocalPaths.NormalizeLocal(t) : null;
            if (from.Length == 0 || (!from.StartsWith('/') && !LocalPaths.IsWindows(from)) || to is null)
                return (ArrErrors.PathMappingInvalid, "Each path mapping needs an absolute *arr path (from) and an absolute Snugshelf path (to).",
                    ProblemText.Of("problems.arr.path_mapping_invalid"));
            if (mappings.Any(m => m.From == from))
                return (ArrErrors.PathMappingInvalid, $"The *arr path '{from}' is mapped twice.",
                    ProblemText.Of("problems.arr.path_mapping_invalid.admin_duplicate", ("path", from)));
            mappings.Add(new PathMapping(from, to));
        }
        if (mappings.Count > MaxPathMappings)
            return (ArrErrors.PathMappingInvalid, $"At most {MaxPathMappings} path mappings.",
                ProblemText.Of("problems.arr.path_mapping_invalid.too_many", ("max", MaxPathMappings)));
        if (JsonSerializer.Serialize(mappings, ArrSettingsJson.Options).Length > MaxPathMappingsLength)
            return (ArrErrors.PathMappingInvalid, "The path mappings are too long.", ProblemText.Of("problems.arr.path_mapping_invalid.too_long"));

        if (!string.IsNullOrWhiteSpace(input.ApiKey))
        {
            if (input.ApiKey.Trim().Length > MaxApiKeyLength)
                return (ArrErrors.ApiKeyRequired, "The API key is too long.", ProblemText.Of("problems.arr.api_key_required.too_long", ("max", MaxApiKeyLength)));
            instance.SecretEncrypted = secrets.ProtectApiKey(input.ApiKey.Trim());
        }

        instance.Name = name;
        instance.BaseUrl = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        var settings = ArrServices.SettingsOf(instance);
        instance.Settings = (settings with
        {
            PathMappings = mappings,
            RemoveEntryAfterDelete = input.RemoveEntryAfterDelete ?? settings.RemoveEntryAfterDelete,
        }).Write();
        return null;
    }

    private static ArrResult<T>? Failed<T>(ExternalServiceChangeOutcome outcome)
        where T : class =>
        outcome.Locked ? RunInProgress<T>() : outcome.RefusedCode is { } code ? Refused<T>(code) : null;

    private static ArrResult<T> RunInProgress<T>()
        where T : class =>
        ArrResult<T>.Fail(StatusCodes.Status409Conflict, CleanupErrors.RunInProgress, "A cleanup run is in progress. Try again when it has finished.");

    private static ArrResult<T> Refused<T>(string code)
        where T : class =>
        ArrResult<T>.Fail(StatusCodes.Status409Conflict, code, "The change was refused because the instance is in use.");

    public async Task<ArrResult<IReadOnlyList<ArrLibraryCoverageView>>> ListLibraryCoverageAsync(CancellationToken cancellationToken)
    {
        var coverage = await ownership.GetLibraryCoverageAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ArrLibraryCoverageView> views = [.. coverage.Select(c => new ArrLibraryCoverageView(c.LibraryId, ArrKinds.ForContent(c.Content), c.InstanceIds, c.Complete))];
        return new ArrResult<IReadOnlyList<ArrLibraryCoverageView>>(views, StatusCodes.Status200OK);
    }

    public async Task<ArrResult<ArrRequestTargetView>> CreateTargetAsync(Guid instanceId, ArrRequestTargetInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await ArrServices.Of(db.ExternalServices.AsNoTracking()).SingleOrDefaultAsync(i => i.Id == instanceId, cancellationToken)
            .ConfigureAwait(false);
        if (instance is null)
            return ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status404NotFound, ArrErrors.NotFound, "*arr instance not found.");
        var target = new ExternalServiceTarget
        {
            ServiceId = instance.Id,
            ContentKind = ExternalContentKinds.ToKey(ArrKinds.ContentOf(ArrKinds.Parse(instance.Kind))),
            Name = string.Empty,
            Quality = ExternalQuality.Standard,
            CreatedAt = time.GetUtcNow(),
        };
        if (await ApplyTargetAsync(db, instance, target, input, cancellationToken).ConfigureAwait(false) is { } refused)
            return refused;
        db.ExternalServiceTargets.Add(target);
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
        var target = await ArrTargets(db).SingleOrDefaultAsync(t => t.Id == targetId, cancellationToken).ConfigureAwait(false);
        if (target is null)
            return TargetNotFound();
        if (input.Version is not { } version)
            return ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status400BadRequest, ArrErrors.TargetFieldInvalid, "version is required.",
                ProblemText.Of("problems.arr.target_field_invalid.version_required"));
        if (version != target.Version)
            return VersionConflict();
        db.Entry(target).Property(t => t.Version).OriginalValue = version;
        var instance = await db.ExternalServices.AsNoTracking().SingleAsync(i => i.Id == target.ServiceId, cancellationToken).ConfigureAwait(false);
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
        var target = await ArrTargets(db).SingleOrDefaultAsync(t => t.Id == targetId, cancellationToken).ConfigureAwait(false);
        if (target is null)
            return TargetNotFound();
        var view = TargetView(target, []);
        db.ExternalServiceTargets.Remove(target);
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
        SnugshelfDbContext db, ExternalService instance, ExternalServiceTarget target, ArrRequestTargetInput input, CancellationToken cancellationToken)
    {
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > ExternalServiceTarget.MaxNameLength)
            return Invalid(ArrErrors.TargetNameInvalid, $"The name needs 1 to {ExternalServiceTarget.MaxNameLength} characters.",
                ProblemText.Of("problems.arr.target_name_invalid.length", ("max", ExternalServiceTarget.MaxNameLength)));
        var kind = ArrKinds.Parse(instance.Kind);
        var fields = ArrTargetFields.Of(input);
        if (ArrTargetValidation.CheckTarget(kind, fields) is { } error)
            return Invalid(error.Code, error.Message, error.Text);
        var profileId = fields.QualityProfileId!.Value;
        if (await db.ExternalServiceTargets.AnyAsync(t => t.ServiceId == instance.Id && t.Name == name && t.Id != target.Id, cancellationToken)
            .ConfigureAwait(false))
            return Invalid(ArrErrors.TargetNameTaken, "Another target of this instance has this name.", ProblemText.Of("problems.arr.target_name_taken"));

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
            return Invalid(ArrErrors.TargetProfileInvalid, "The quality profile does not exist on the instance.", ProblemText.Of("problems.arr.target_profile_invalid"));
        var root = KnownRoot(roots, input.RootFolderPath!);
        var animeRoot = input.AnimeRootFolderPath is null ? null : KnownRoot(roots, input.AnimeRootFolderPath);
        if (root is null || (input.AnimeRootFolderPath is not null && animeRoot is null))
            return Invalid(ArrErrors.TargetRootInvalid, "The root folder does not exist on the instance.", ProblemText.Of("problems.arr.target_root_invalid"));
        var known = tags.Select(t => t.Id).ToHashSet();
        if ((input.Tags ?? []).Any(t => !known.Contains(t)) || (input.AnimeTags ?? []).Any(t => !known.Contains(t)))
            return Invalid(ArrErrors.TargetTagInvalid, "A tag does not exist on the instance.", ProblemText.Of("problems.arr.target_tag_invalid"));

        target.Name = name;
        target.Quality = input.Is4K == true ? ExternalQuality.Uhd : ExternalQuality.Standard;
        target.IsDefault = input.IsDefault ?? false;
        target.Settings = ArrTargetValidation.Normalize(kind, fields, root, animeRoot).Write();
        return null;

        static ArrResult<ArrRequestTargetView> Invalid(string code, string message, ProblemText text) =>
            ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status400BadRequest, code, message, text);
    }

    /// <summary>The root folder as the instance spells it, compared without trailing separators (Windows paths case-insensitive).</summary>
    private static string? KnownRoot(IEnumerable<ArrRootFolder> roots, string path)
    {
        var wanted = LocalPaths.TrimEnd(path);
        var comparison = LocalPaths.IsWindows(wanted) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return roots.Select(r => r.Path).FirstOrDefault(r => r is not null && string.Equals(LocalPaths.TrimEnd(r), wanted, comparison));
    }

    /// <summary>
    /// Saves in an explicit transaction. A new default first clears the previous default of the same (content kind, quality) with
    /// <c>ExecuteUpdateAsync</c>, so the partial unique index never sees two; a parallel save that wins anyway gives 409.
    /// </summary>
    private static async Task<ArrResult<ArrRequestTargetView>?> SaveTargetAsync(SnugshelfDbContext db, ExternalServiceTarget target, CancellationToken cancellationToken)
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (target.IsDefault)
            {
                await db.ExternalServiceTargets
                    .Where(t => t.ContentKind == target.ContentKind && t.Quality == target.Quality && t.IsDefault && t.Id != target.Id)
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
            if (await db.ExternalServiceTargets.AnyAsync(t => t.ServiceId == target.ServiceId && t.Name == target.Name && t.Id != target.Id,
                cancellationToken).ConfigureAwait(false))
                return ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status400BadRequest, ArrErrors.TargetNameTaken,
                    "Another target of this instance has this name.");
            return ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status409Conflict, ArrErrors.TargetConflict,
                "Another default of this kind and quality was saved at the same time. Reload and try again.");
        }
    }

    /// <summary>Targets of *arr services only: a target of an addon service is unknown here.</summary>
    private static IQueryable<ExternalServiceTarget> ArrTargets(SnugshelfDbContext db) =>
        db.ExternalServiceTargets.Where(t => ArrServices.Of(db.ExternalServices).Any(s => s.Id == t.ServiceId));

    private static ArrResult<ArrRequestTargetView> TargetNotFound() =>
        ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status404NotFound, ArrErrors.TargetNotFound, "Request target not found.");

    private static ArrResult<ArrRequestTargetView> VersionConflict() =>
        ArrResult<ArrRequestTargetView>.Fail(StatusCodes.Status409Conflict, ArrErrors.VersionConflict, "The target was changed in the meantime.");

    private async Task<ArrRequestTargetView> TargetViewAsync(SnugshelfDbContext db, ExternalService instance, ExternalServiceTarget target, CancellationToken cancellationToken)
    {
        var all = await libraries.LoadAsync(db, cancellationToken).ConfigureAwait(false);
        return TargetView(target, Warnings(target, ArrServices.SettingsOf(instance).PathMappings, ArrLibraryFolders.FoldersOf(all, ArrKinds.Parse(instance.Kind))));
    }

    /// <summary><see cref="ArrErrors.TargetRootOutsideLibraries"/> when a mapped root folder lies under no library folder of the kind.</summary>
    private IReadOnlyList<string> Warnings(ExternalServiceTarget target, IReadOnlyList<PathMapping> mappings, IReadOnlyList<string> folders)
    {
        var settings = TargetSettingsOf(target);
        var outside = new[] { settings.RootFolderPath, settings.AnimeRootFolderPath }.OfType<string>()
            .Any(root => mapper.ToLocal(root, mappings) is not { } local || !ArrLibraryFolders.IsUnderAny(local, folders));
        return outside ? [ArrErrors.TargetRootOutsideLibraries] : [];
    }

    /// <summary>Targets of <paramref name="instances"/> with warnings: standard before 4K, default first, then name.</summary>
    private async Task<Dictionary<Guid, List<ArrRequestTargetView>>> TargetsAsync(
        SnugshelfDbContext db, IReadOnlyList<ExternalService> instances, CancellationToken cancellationToken)
    {
        var ids = instances.Select(i => i.Id).ToList();
        var rows = await db.ExternalServiceTargets.AsNoTracking().Where(t => ids.Contains(t.ServiceId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
            return [];
        var all = await libraries.LoadAsync(db, cancellationToken).ConfigureAwait(false);
        var byId = instances.ToDictionary(i => i.Id);
        return rows
            .OrderBy(t => t.Quality == ExternalQuality.Uhd).ThenByDescending(t => t.IsDefault).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id)
            .GroupBy(t => t.ServiceId)
            .ToDictionary(group => group.Key, group =>
            {
                var instance = byId[group.Key];
                var mappings = ArrServices.SettingsOf(instance).PathMappings;
                var folders = ArrLibraryFolders.FoldersOf(all, ArrKinds.Parse(instance.Kind));
                return group.Select(t => TargetView(t, Warnings(t, mappings, folders))).ToList();
            });
    }

    /// <summary>The target's settings; a row the *arr code did not write reads as the record's defaults.</summary>
    internal static ArrTargetSettings TargetSettingsOf(ExternalServiceTarget target) => ArrTargetSettings.Parse(target.Settings) ?? new ArrTargetSettings();

    /// <summary>The *arr kind of a target from its content kind (a copy of its instance's).</summary>
    internal static ArrKind KindOf(ExternalServiceTarget target) =>
        ExternalContentKinds.TryParse(target.ContentKind, out var content) && ArrKinds.ForContent(content) is { } kind
            ? kind
            : throw new InvalidOperationException($"Target {target.Id} has no *arr content kind.");

    internal static ArrRequestTargetView TargetView(ExternalServiceTarget target, IReadOnlyList<string> warnings)
    {
        var settings = TargetSettingsOf(target);
        return new(
            target.Id,
            target.ServiceId,
            KindOf(target),
            target.Name,
            target.Quality == ExternalQuality.Uhd,
            target.IsDefault,
            settings.QualityProfileId,
            settings.RootFolderPath,
            [.. settings.Tags],
            settings.MinimumAvailability,
            settings.SeriesType,
            settings.SeasonFolders,
            settings.AnimeQualityProfileId,
            settings.AnimeRootFolderPath,
            [.. settings.AnimeTags],
            settings.SearchOnAdd,
            target.Version,
            warnings,
            target.CreatedAt,
            settings.TagRequestsWithUser);
    }

    private static ArrInstanceView View(ExternalService instance, IReadOnlyDictionary<Guid, List<ArrRequestTargetView>> targets)
    {
        var settings = ArrServices.SettingsOf(instance);
        return new(
            instance.Id,
            ArrKinds.Parse(instance.Kind),
            instance.Name,
            instance.BaseUrl,
            settings.PathMappings,
            settings.RemoveEntryAfterDelete,
            !string.IsNullOrEmpty(instance.WebhookSecretHash),
            instance.CreatedAt,
            targets.TryGetValue(instance.Id, out var list) ? list : []);
    }
}

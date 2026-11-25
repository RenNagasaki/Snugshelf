using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Paths;
using Snugshelf.Core.Security;
using Snugshelf.Data;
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
    IReadOnlyList<Guid> LibraryIds,
    DateTimeOffset CreatedAt);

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
    IReadOnlyList<ArrTestRootFolder> RootFolders);

/// <summary>Root-Folder der Instanz, über das Pfad-Mapping abgebildet: <see cref="LocalExists"/> zeigt, ob das Mapping stimmt.</summary>
public sealed record ArrTestRootFolder(string Path, bool Accessible, string? LocalPath, bool LocalExists);

public sealed record ArrResult<T>(T? Value, int Status, string? Code = null, string? Message = null)
    where T : class
{
    public static ArrResult<T> Fail(int status, string code, string message) => new(null, status, code, message);
}

/// <summary>Instanz samt entschlüsselter Verbindung, Mappings und den Ordnern ihrer Bibliotheken (für Webhook und <c>dateAdded</c>).</summary>
public sealed record ArrTarget(
    ArrInstance Instance,
    ArrConnection? Connection,
    IReadOnlyList<PathMapping> Mappings,
    IReadOnlyList<ArrLibraryFolder> LibraryFolders);

public sealed record ArrLibraryFolder(Guid LibraryId, string Path);

/// <summary>
/// *arr-Instanzen anlegen, ändern, löschen, testen (ARCHITECTURE §7 „Integrationen“, D20). Nur für Admins, die Endpunkte
/// prüfen die Rolle. Die URL setzt nur ein Admin und darf intern sein (ARCHITECTURE §5 SSRF).
/// </summary>
public sealed class ArrInstanceService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ArrSecrets secrets,
    ArrApi api,
    Core.Paths.IPathMapper mapper,
    TimeProvider time)
{
    public const int MaxPathMappings = 50;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<ArrInstanceView>> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instances = await db.ArrInstances.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var links = await LibraryLinksAsync(db, cancellationToken).ConfigureAwait(false);
        return [.. instances.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id).Select(i => View(i, links))];
    }

    public async Task<ArrInstanceView?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await db.ArrInstances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        return instance is null ? null : View(instance, await LibraryLinksAsync(db, cancellationToken).ConfigureAwait(false));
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

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        db.ArrInstances.Add(instance);
        AuditSecretIssued(db, instance.Id, renewed: false, actorId, ip);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var view = View(instance, new Dictionary<Guid, List<Guid>>());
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
        if (Apply(instance, input) is { } error)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status400BadRequest, error.Code, error.Message);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ArrResult<ArrInstanceView>(View(instance, await LibraryLinksAsync(db, cancellationToken).ConfigureAwait(false)), StatusCodes.Status200OK);
    }

    /// <summary>
    /// Löscht eine Instanz. Zeigt noch eine Bibliothek auf sie → 409 <see cref="ArrErrors.InUse"/>: Der Admin löst die
    /// Zuordnung erst per <c>PUT /libraries/{id}</c>, damit eine Bibliothek nie still ohne *arr dasteht (D12, Review E-10).
    /// Offene Unmonitor-Pflichten → 409 <see cref="ArrErrors.UnmonitorPending"/>.
    /// </summary>
    public async Task<ArrResult<ArrInstanceView>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await db.ArrInstances.SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        if (instance is null)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status404NotFound, ArrErrors.NotFound, "*arr instance not found.");
        var libraries = await db.Libraries.AsNoTracking().Where(l => l.ArrInstanceId == id).Select(l => l.Name)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (libraries.Count > 0)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status409Conflict, ArrErrors.InUse,
                $"Libraries still use this instance: {string.Join(", ", libraries.Order(StringComparer.OrdinalIgnoreCase))}.");
        var pending = await db.ArrUnmonitorPending.CountAsync(a => a.ArrInstanceId == id, cancellationToken).ConfigureAwait(false);
        if (pending > 0)
            return ArrResult<ArrInstanceView>.Fail(StatusCodes.Status409Conflict, ArrErrors.UnmonitorPending,
                $"{pending} items deleted through this instance still have to be unmonitored. Wait for the next cleanup run or fix the connection.");
        var view = View(instance, new Dictionary<Guid, List<Guid>>());
        db.ArrInstances.Remove(instance);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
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

    /// <summary>Verbindungstest: Status (Name, Version, passt die Art?) und Root-Folder samt abgebildetem lokalen Pfad.</summary>
    public async Task<ArrResult<ArrTestResult>> TestAsync(Guid id, CancellationToken cancellationToken)
    {
        var target = await LoadTargetAsync(id, cancellationToken).ConfigureAwait(false);
        if (target is null)
            return ArrResult<ArrTestResult>.Fail(StatusCodes.Status404NotFound, ArrErrors.NotFound, "*arr instance not found.");
        if (target.Connection is not { } connection)
            return Ok(new ArrTestResult(false, ArrErrors.ApiKeyUnreadable, "The stored API key cannot be decrypted. Enter it again.", null, null, []));
        ArrSystemStatus status;
        try
        {
            status = await api.GetStatusAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (ArrApiException e)
        {
            return Ok(new ArrTestResult(false, e.Code, e.Message, null, null, []));
        }
        var expected = target.Instance.Kind.ToString();
        if (!string.Equals(status.AppName, expected, StringComparison.OrdinalIgnoreCase))
            return Ok(new ArrTestResult(false, ArrErrors.KindMismatch, $"The instance is {status.AppName ?? "unknown"}, not {expected}.", status.AppName, status.Version, []));
        List<ArrRootFolder> roots;
        try
        {
            roots = await api.GetRootFoldersAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (ArrApiException e)
        {
            return Ok(new ArrTestResult(false, e.Code, e.Message, status.AppName, status.Version, []));
        }
        var folders = roots.Where(r => !string.IsNullOrEmpty(r.Path)).Select(r =>
        {
            var local = mapper.ToLocal(r.Path!, target.Mappings);
            return new ArrTestRootFolder(r.Path!, r.Accessible, local, local is not null && Directory.Exists(local));
        }).ToList();
        return Ok(new ArrTestResult(true, null, null, status.AppName, status.Version, folders));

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

    /// <summary>Instanz mit Verbindung (<c>null</c>, wenn der Key unlesbar ist), Mappings und Ordnern der Bibliotheken ohne <c>DeletingAt</c>.</summary>
    public async Task<ArrTarget?> LoadTargetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var instance = await db.ArrInstances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
        if (instance is null)
            return null;
        var folders = await db.LibraryFolders.AsNoTracking()
            .Where(f => db.Libraries.Any(l => l.Id == f.LibraryId && l.ArrInstanceId == id && l.DeletingAt == null))
            .Select(f => new ArrLibraryFolder(f.LibraryId, f.Path))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var key = secrets.UnprotectApiKey(instance.ApiKeyEncrypted);
        var connection = key is null ? null : new ArrConnection(instance.Kind, BaseUri(instance.BaseUrl), key);
        return new ArrTarget(instance, connection, ReadMappings(instance.PathMappings), folders);
    }

    public static IReadOnlyList<PathMapping> ReadMappings(string json) =>
        JsonSerializer.Deserialize<List<PathMapping>>(json, Json) ?? [];

    private static Uri BaseUri(string baseUrl) => new(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/", UriKind.Absolute);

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

    private static async Task<Dictionary<Guid, List<Guid>>> LibraryLinksAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        var rows = await db.Libraries.AsNoTracking().Where(l => l.ArrInstanceId != null)
            .Select(l => new { Instance = l.ArrInstanceId!.Value, l.Id }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.GroupBy(r => r.Instance).ToDictionary(g => g.Key, g => g.Select(r => r.Id).Order().ToList());
    }

    private static ArrInstanceView View(ArrInstance instance, IReadOnlyDictionary<Guid, List<Guid>> links) => new(
        instance.Id,
        instance.Kind,
        instance.Name,
        instance.BaseUrl,
        ReadMappings(instance.PathMappings),
        instance.RemoveEntryAfterDelete,
        !string.IsNullOrEmpty(instance.WebhookSecretHash),
        links.TryGetValue(instance.Id, out var ids) ? ids : [],
        instance.CreatedAt);
}

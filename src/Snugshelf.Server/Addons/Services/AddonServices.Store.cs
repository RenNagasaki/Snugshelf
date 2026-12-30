using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Managers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Integrations;
using Snugshelf.Data.Security;
using Snugshelf.Integrations.Registries;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.Server.Addons.Services;

/// <summary>
/// The host side of <see cref="IAddonServices"/> (decision 1, 14 of plan <c>m8-ext-requests-managers</c>): service rows and
/// targets of one addon id per call. A kind counts only when the addon registered it at this start; the points of a new
/// row are the ones the addon registers for the kind. Create, delete and an update that changes the base URL or (by the
/// kind's media manager) the ownership run <see cref="ExternalServiceChanges"/>; a held lock or a refusing participant
/// answers <see cref="AddonServiceCodes.Busy"/> with its <see cref="AddonServiceException.RefusedCode"/>. Addon code (target
/// validation, <c>IsOwnershipChange</c>) runs guarded and before any transaction.
/// </summary>
public sealed partial class AddonServiceStore(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IRequestBackendRegistry backendRegistry,
    IMediaManagerRegistry managerRegistry,
    IRequestBackends backends,
    IMediaManagers managers,
    IDataProtectionProvider protection,
    ExternalServiceChanges changes,
    ILibraryTypeRegistry libraryTypes,
    AddonRegistry addons,
    IHttpContextAccessor http,
    TimeProvider time)
{
    // The purpose the *arr API keys were stored with before the addons, so older rows and a rolled back image stay readable.
    public const string SecretPurpose = ServiceSecretProtection.Purpose;

    private readonly IDataProtector _protector = protection.CreateProtector(SecretPurpose);

    public async Task<IReadOnlyList<ServiceRecord>> ListAsync(string addonId, string? kind, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = db.ExternalServices.AsNoTracking().Where(s => s.AddonId == addonId);
        if (kind is not null)
            query = query.Where(s => s.Kind == kind);
        var rows = await query.ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id).Select(ServiceRecords.Of)];
    }

    public async Task<ServiceRecord?> GetAsync(string addonId, Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await Own(db.ExternalServices.AsNoTracking(), addonId).SingleOrDefaultAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false);
        return row is null ? null : ServiceRecords.Of(row);
    }

    /// <summary>Every library without <c>DeletingAt</c>, ordered by id, folders ordered ordinally.</summary>
    public async Task<IReadOnlyList<ServiceLibrary>> ListLibrariesAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var libraries = await db.Libraries.AsNoTracking().Where(l => l.DeletingAt == null).Select(l => new { l.Id, l.Type })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var folders = await db.LibraryFolders.AsNoTracking().Where(f => db.Libraries.Any(l => l.Id == f.LibraryId && l.DeletingAt == null))
            .Select(f => new { f.LibraryId, f.Path }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var byLibrary = folders.ToLookup(f => f.LibraryId, f => f.Path);
        return
        [
            .. libraries.OrderBy(l => l.Id).Select(l => new ServiceLibrary(l.Id,
                libraryTypes.ContentKindOf(l.Type) is { } kind ? ExternalContentKinds.ToKey(kind) : null,
                [.. byLibrary[l.Id].Order(StringComparer.Ordinal)])),
        ];
    }

    public Task<ServiceRecord> CreateAsync(string addonId, ServiceInput input, CancellationToken cancellationToken) =>
        CreateAsync(addonId, input, (_, _) => { }, cancellationToken);

    public async Task<ServiceCreated> CreateAsync(string addonId, ServiceInput input, ServiceSecretAudit audit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audit);
        var kind = AuditKind(addonId, audit);
        var issued = ServiceWebhookSecrets.Issue();
        var created = await CreateAsync(addonId, input, (context, row) =>
        {
            row.WebhookSecretHash = issued.Hash;
            AddAudit(context, kind, row.Id, renewed: false, audit.ActorId);
        }, cancellationToken).ConfigureAwait(false);
        return new ServiceCreated(created, issued.Plain);
    }

    private async Task<ServiceRecord> CreateAsync(string addonId, ServiceInput input, Action<SnugshelfDbContext, ExternalService> complete,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var registration = Registration(addonId, input.Kind) ?? throw new AddonServiceException(AddonServiceCodes.KindUnknown,
            $"The kind '{input.Kind}' is not registered by this addon.");
        var row = new ExternalService
        {
            AddonId = addonId,
            Kind = input.Kind,
            Name = string.Empty,
            BaseUrl = string.Empty,
            SecretEncrypted = string.Empty,
            Points = ServicePoints.Format(registration.Points),
            CreatedAt = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow()),
        };
        Apply(row, input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var outcome = await changes.CommitAsync(db, Change(ExternalServiceChangeKind.Created, row), context =>
        {
            context.ExternalServices.Add(row);
            complete(context, row);
        }, cancellationToken).ConfigureAwait(false);
        ThrowIfRefused(outcome);
        return ServiceRecords.Of(row);
    }

    public async Task<ServiceRecord> UpdateAsync(string addonId, Guid id, ServiceInput input, long expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await FindAsync(db, addonId, id, cancellationToken).ConfigureAwait(false);
        if (row.Version != expectedVersion)
            throw Conflict();
        if (!string.Equals(input.Kind, row.Kind, StringComparison.Ordinal))
            throw Invalid("The kind of a service cannot change.");
        var (baseUrl, settings) = (row.BaseUrl, row.Settings);
        Apply(row, input);
        db.Entry(row).Property(s => s.Version).OriginalValue = expectedVersion;
        var change = Change(ExternalServiceChangeKind.Updated, row) with
        {
            BaseUrlChanged = !string.Equals(baseUrl, row.BaseUrl, StringComparison.Ordinal),
            SettingsChanged = IsOwnershipChange(row, settings),
        };
        try
        {
            ThrowIfRefused(await changes.CommitAsync(db, change, null, cancellationToken).ConfigureAwait(false));
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw Conflict(e);
        }
        return ServiceRecords.Of(row);
    }

    public async Task DeleteAsync(string addonId, Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await FindAsync(db, addonId, id, cancellationToken).ConfigureAwait(false);
        await ThrowIfActionsPendingAsync(db, id, null, cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfRefused(await changes.CommitAsync(db, Change(ExternalServiceChangeKind.Deleted, row), context => context.ExternalServices.Remove(row),
                cancellationToken).ConfigureAwait(false));
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw Conflict(e);
        }
        catch (DbUpdateException e)
        {
            // A cleanup run that ended after the first count may have left an action; its foreign key refuses the delete.
            db.ChangeTracker.Clear();
            await ThrowIfActionsPendingAsync(db, id, e, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task ThrowIfActionsPendingAsync(SnugshelfDbContext db, Guid serviceId, Exception? inner, CancellationToken cancellationToken)
    {
        var pending = await db.ExternalPendingActions.CountAsync(a => a.ServiceId == serviceId, cancellationToken).ConfigureAwait(false);
        if (pending > 0)
            throw new AddonServiceException(AddonServiceCodes.Busy, "Actions deleted through this service are still pending.", inner)
            {
                RefusedCode = AddonServiceRefusals.ActionsPending,
                PendingActions = pending,
            };
    }

    public async Task<string?> ReadSecretAsync(string addonId, Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await Own(db.ExternalServices.AsNoTracking(), addonId).SingleOrDefaultAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false)
            ?? throw NotFound();
        if (string.IsNullOrEmpty(row.SecretEncrypted))
            return null;
        try
        {
            return _protector.Unprotect(row.SecretEncrypted);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public Task<string> IssueWebhookSecretAsync(string addonId, Guid id, CancellationToken cancellationToken) =>
        IssueWebhookSecretAsync(addonId, id, db => SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.ServiceWebhookSecretIssued,
            new JsonObject { ["addonId"] = addonId, ["serviceId"] = id.ToString() }), time.GetUtcNow()), cancellationToken);

    public async Task<string> IssueWebhookSecretAsync(string addonId, Guid id, ServiceSecretAudit audit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audit);
        var kind = AuditKind(addonId, audit);
        return await IssueWebhookSecretAsync(addonId, id, db => AddAudit(db, kind, id, renewed: true, audit.ActorId), cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<string> IssueWebhookSecretAsync(string addonId, Guid id, Action<SnugshelfDbContext> addAudit, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await FindAsync(db, addonId, id, cancellationToken).ConfigureAwait(false);
        var issued = ServiceWebhookSecrets.Issue();
        row.WebhookSecretHash = issued.Hash;
        addAudit(db);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw Conflict(e);
        }
        return issued.Plain;
    }

    private SecurityAuditKind AuditKind(string addonId, ServiceSecretAudit audit)
    {
        if (addons.Find(addonId)?.Contributions.AuditKinds.Contains(audit.Kind, StringComparer.Ordinal) != true)
            throw new ArgumentException($"Audit kind '{audit.Kind}' is not registered by addon {addonId}.", nameof(audit));
        return SecurityAuditKind.From(addonId + ":" + audit.Kind);
    }

    private void AddAudit(SnugshelfDbContext db, SecurityAuditKind kind, Guid serviceId, bool renewed, Guid? actorId) =>
        SecurityAuditService.Add(db, new SecurityAuditEntry(kind, new JsonObject { ["serviceId"] = serviceId.ToString(), ["renewed"] = renewed },
            ActorId: actorId, Ip: http.HttpContext?.Connection.RemoteIpAddress?.ToString()), time.GetUtcNow());

    private static IQueryable<ExternalService> Own(IQueryable<ExternalService> services, string addonId) => services.Where(s => s.AddonId == addonId);

    private static async Task<ExternalService> FindAsync(SnugshelfDbContext db, string addonId, Guid id, CancellationToken cancellationToken) =>
        await Own(db.ExternalServices, addonId).SingleOrDefaultAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false) ?? throw NotFound();

    /// <summary>Every point and the content kinds (canonical order) the addon registers for <paramref name="kind"/> at this start.</summary>
    private KindRegistration? Registration(string addonId, string? kind)
    {
        if (!ServiceRules.IsValidKind(kind))
            return null;
        var infos = new[] { backendRegistry.Find(addonId, kind!), managerRegistry.Find(addonId, kind!) }.OfType<ServicePointInfo>().ToList();
        if (infos.Count == 0)
            return null;
        var points = infos.SelectMany(i => i.Points).ToHashSet(StringComparer.Ordinal);
        var kinds = infos.SelectMany(i => i.ContentKinds).ToHashSet(StringComparer.Ordinal);
        List<ContentKind> content = [];
        foreach (var key in new[] { ExternalContentKinds.Movie, ExternalContentKinds.Series })
        {
            if (kinds.Contains(key) && ExternalContentKinds.TryParse(key, out var parsed))
                content.Add(parsed);
        }
        return new KindRegistration([.. ServicePoints.All.Where(points.Contains)], content);
    }

    private ExternalServiceChange Change(ExternalServiceChangeKind change, ExternalService row) =>
        new(change, row.Id, row.AddonId, row.Kind, ExternalServiceChange.PointsOf(row.Points), Registration(row.AddonId, row.Kind)?.ContentKinds ?? []);

    /// <summary>A settings change counts for ownership only through the kind's media manager on a row with that point.</summary>
    private bool IsOwnershipChange(ExternalService row, string oldSettings)
    {
        if (string.Equals(oldSettings, row.Settings, StringComparison.Ordinal) || !ServicePoints.Has(row.Points, ServicePoints.MediaManager))
            return false;
        return managers.For(row.AddonId, row.Kind) is { } manager && manager.IsOwnershipChange(oldSettings, row.Settings);
    }

    private void Apply(ExternalService row, ServiceInput input)
    {
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > ExternalService.MaxNameLength)
            throw Invalid($"The name needs 1 to {ExternalService.MaxNameLength} characters.");
        var url = input.BaseUrl?.Trim() ?? string.Empty;
        if (url.Length > ExternalService.MaxBaseUrlLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !string.IsNullOrEmpty(uri.UserInfo))
            throw Invalid("The base URL is an absolute http(s) URL without query, fragment or credentials.");
        var settings = input.SettingsJson ?? string.Empty;
        if (settings.Length > ExternalService.MaxSettingsLength || !IsJsonObject(settings))
            throw Invalid($"The settings are a JSON object of at most {ExternalService.MaxSettingsLength} characters.");
        if (input.Secret is { } secret)
        {
            if (string.IsNullOrWhiteSpace(secret))
                throw Invalid("A secret needs at least one character; leave it out to keep the stored one.");
            var encrypted = _protector.Protect(secret);
            if (encrypted.Length > ExternalService.MaxSecretLength)
                throw Invalid("The secret is too long.");
            row.SecretEncrypted = encrypted;
        }
        row.Name = name;
        row.BaseUrl = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        row.Settings = settings;
    }

    private static bool IsJsonObject(string json)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void ThrowIfRefused(ExternalServiceChangeOutcome outcome)
    {
        if (outcome.Locked)
            throw new AddonServiceException(AddonServiceCodes.Busy, "A cleanup run uses the services; try again when it has finished.")
            {
                RefusedCode = AddonServiceRefusals.RunInProgress,
            };
        if (outcome.RefusedCode is { } code)
            throw new AddonServiceException(AddonServiceCodes.Busy, $"The change was refused because the service is in use ({code}).")
            {
                RefusedCode = code,
            };
    }

    private static AddonServiceException NotFound() => new(AddonServiceCodes.NotFound, "The service or target is unknown.");

    private static AddonServiceException Conflict(Exception? inner = null) =>
        new(AddonServiceCodes.Conflict, "The row was changed in the meantime.", inner);

    private static AddonServiceException Invalid(string message) => new(AddonServiceCodes.Invalid, message);

    private sealed record KindRegistration(IReadOnlyList<string> Points, IReadOnlyList<ContentKind> ContentKinds);
}

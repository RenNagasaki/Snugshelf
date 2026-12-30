using Snugshelf.Integrations.Registries;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Data;

namespace Snugshelf.Server.Addons.Services;

/// <summary>
/// Request targets of the addon's services: only a row with the point <c>request-backend</c> whose kind the addon
/// registers as a request backend has targets; content kind among the backend's, settings validated and normalized by
/// the backend; at most one default per (content kind, quality) across all services: a new default clears every other
/// one in the same transaction, *arr and other addons included, like the *arr targets.
/// </summary>
public sealed partial class AddonServiceStore
{
    public async Task<IReadOnlyList<ServiceTargetRecord>> ListTargetsAsync(string addonId, Guid serviceId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await FindServiceAsync(db, addonId, serviceId, cancellationToken).ConfigureAwait(false);
        var rows = await db.ExternalServiceTargets.AsNoTracking().Where(t => t.ServiceId == serviceId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(t => t.ContentKind, StringComparer.Ordinal).ThenBy(t => t.Quality, StringComparer.Ordinal)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id).Select(ServiceRecords.Of)];
    }

    public async Task<ServiceTargetRecord> CreateTargetAsync(string addonId, Guid serviceId, ServiceTargetInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var service = await FindServiceAsync(db, addonId, serviceId, cancellationToken).ConfigureAwait(false);
        var target = new ExternalServiceTarget
        {
            ServiceId = service.Id,
            ContentKind = string.Empty,
            Name = string.Empty,
            Quality = string.Empty,
            CreatedAt = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow()),
        };
        await ApplyTargetAsync(db, service, target, input, cancellationToken).ConfigureAwait(false);
        db.ExternalServiceTargets.Add(target);
        await SaveTargetAsync(db, target, cancellationToken).ConfigureAwait(false);
        return ServiceRecords.Of(target);
    }

    public async Task<ServiceTargetRecord> UpdateTargetAsync(string addonId, Guid serviceId, Guid targetId, ServiceTargetInput input, long expectedVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var service = await FindServiceAsync(db, addonId, serviceId, cancellationToken).ConfigureAwait(false);
        var target = await db.ExternalServiceTargets.SingleOrDefaultAsync(t => t.Id == targetId && t.ServiceId == service.Id, cancellationToken)
            .ConfigureAwait(false) ?? throw NotFound();
        if (target.Version != expectedVersion)
            throw Conflict();
        db.Entry(target).Property(t => t.Version).OriginalValue = expectedVersion;
        await ApplyTargetAsync(db, service, target, input, cancellationToken).ConfigureAwait(false);
        await SaveTargetAsync(db, target, cancellationToken).ConfigureAwait(false);
        return ServiceRecords.Of(target);
    }

    public async Task DeleteTargetAsync(string addonId, Guid serviceId, Guid targetId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var service = await FindServiceAsync(db, addonId, serviceId, cancellationToken).ConfigureAwait(false);
        var deleted = await db.ExternalServiceTargets.Where(t => t.Id == targetId && t.ServiceId == service.Id)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (deleted == 0)
            throw NotFound();
    }

    private static async Task<ExternalService> FindServiceAsync(SnugshelfDbContext db, string addonId, Guid serviceId, CancellationToken cancellationToken) =>
        await Own(db.ExternalServices.AsNoTracking(), addonId).SingleOrDefaultAsync(s => s.Id == serviceId, cancellationToken).ConfigureAwait(false)
        ?? throw NotFound();

    private async Task ApplyTargetAsync(SnugshelfDbContext db, ExternalService service, ExternalServiceTarget target, ServiceTargetInput input,
        CancellationToken cancellationToken)
    {
        var info = ServicePoints.Has(service.Points, ServicePoints.RequestBackend) ? backendRegistry.Find(service.AddonId, service.Kind) : null;
        if (info is null || backends.For(service.AddonId, service.Kind) is not { } backend)
            throw Invalid("The service is not a request backend of this addon, so it has no targets.");
        if (!info.ContentKinds.Contains(input.ContentKind, StringComparer.Ordinal))
            throw Invalid($"The request backend does not take the content kind '{input.ContentKind}'.");
        if (!ServiceRules.IsQuality(input.Quality))
            throw Invalid($"The quality is '{ServiceRules.Standard}' or '{ServiceRules.Uhd}'.");
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > ExternalServiceTarget.MaxNameLength)
            throw Invalid($"The name needs 1 to {ExternalServiceTarget.MaxNameLength} characters.");
        var validation = backend.ValidateTargetSettings(input.SettingsJson ?? string.Empty);
        if (validation.NormalizedJson is not { } settings)
            throw Invalid($"The request backend refused the target settings ({validation.Code}): {validation.Message}");
        if (settings.Length > ExternalServiceTarget.MaxSettingsLength)
            throw Invalid($"The target settings are longer than {ExternalServiceTarget.MaxSettingsLength} characters.");
        if (await db.ExternalServiceTargets.AnyAsync(t => t.ServiceId == service.Id && t.Name == name && t.Id != target.Id, cancellationToken)
            .ConfigureAwait(false))
            throw NameTaken();

        target.ContentKind = input.ContentKind;
        target.Name = name;
        target.Quality = input.Quality;
        target.IsDefault = input.IsDefault;
        target.Settings = settings;
    }

    /// <summary>
    /// A new default first clears the previous default of the same (content kind, quality), so the partial unique index never
    /// sees two; a parallel save that won the name or the default anyway is refused.
    /// </summary>
    private static async Task SaveTargetAsync(SnugshelfDbContext db, ExternalServiceTarget target, CancellationToken cancellationToken)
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
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw Conflict(e);
        }
        catch (DbUpdateException e)
        {
            db.ChangeTracker.Clear();
            if (await db.ExternalServiceTargets.AnyAsync(t => t.ServiceId == target.ServiceId && t.Name == target.Name && t.Id != target.Id,
                cancellationToken).ConfigureAwait(false))
                throw NameTaken(e);
            if (!target.IsDefault)
                throw Conflict(e);
            throw new AddonServiceException(AddonServiceCodes.Conflict,
                "Another default of this content kind and quality was saved at the same time. Try again.", e)
            {
                RefusedCode = AddonServiceRefusals.TargetDefaultConflict,
            };
        }
    }

    private static AddonServiceException NameTaken(Exception? inner = null) =>
        new(AddonServiceCodes.Invalid, "Another target of this service has this name.", inner) { RefusedCode = AddonServiceRefusals.TargetNameTaken };
}

using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// The instance operations (D20, D145): list, create, change, delete, webhook secret and library coverage. Only an admin sets the
/// URL and it may be internal. A committed change of URL, path mappings or <c>removeEntryAfterDelete</c> reports the holdings (D148).
/// </summary>
internal sealed class ArrInstanceService(IAddonServices services, ArrViews views, ArrOwnershipService ownership, IRequestBackendEvents events)
{
    /// <summary>The audit kind of an issued webhook secret, which gives access to the webhook.</summary>
    public const string SecretIssuedAudit = "webhook-secret-issued";

    private const string Path = "/api/v1/integrations/arr/";

    public async Task<AddonResult> ListAsync(CancellationToken cancellationToken)
    {
        var instances = await services.ListInstancesAsync(cancellationToken).ConfigureAwait(false);
        return AddonResult.Json(await views.InstancesAsync(instances, cancellationToken).ConfigureAwait(false));
    }

    public async Task<AddonResult> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await services.FindInstanceAsync(id, cancellationToken).ConfigureAwait(false) is { } instance
            ? AddonResult.Json(await views.InstanceAsync(instance, cancellationToken).ConfigureAwait(false))
            : ArrAnswers.NotFound();

    public async Task<AddonResult> CreateAsync(ArrInstanceInput input, Guid actorId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Kind is not { } kind || !Enum.IsDefined(kind))
            return ArrAnswers.Problem(ArrErrors.KindInvalid, 400);
        if (string.IsNullOrWhiteSpace(input.ApiKey))
            return ArrAnswers.Problem(ArrErrors.ApiKeyRequired, 400);
        var (service, refused) = ArrInstanceValidation.Check(kind, input, new ArrServiceSettings());
        if (service is null)
            return refused!;
        return await ArrAnswers.RunAsync(async () =>
        {
            var created = await services.CreateAsync(service, new ServiceSecretAudit(SecretIssuedAudit, actorId), cancellationToken).ConfigureAwait(false);
            return AddonResult.Created(Path + created.Service.Id, new ArrInstanceCreated(ArrViews.Instance(created.Service, []), created.WebhookSecret));
        }, ArrAnswers.NotFound).ConfigureAwait(false);
    }

    public Task<AddonResult> UpdateAsync(Guid id, ArrInstanceInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ArrAnswers.RunAsync(async () =>
        {
            if (await services.FindInstanceAsync(id, cancellationToken).ConfigureAwait(false) is not { } stored)
                return ArrAnswers.NotFound();
            var kind = ArrKinds.Parse(stored.Kind);
            if (input.Kind is { } wanted && wanted != kind)
                return ArrAnswers.Problem(ArrErrors.KindInvalid, 400, "fixed");
            var (service, refused) = ArrInstanceValidation.Check(kind, input, ArrConnections.SettingsOf(stored));
            if (service is null)
                return refused!;
            var changed = await services.UpdateAsync(id, service, stored.Version, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(stored.BaseUrl, changed.BaseUrl, StringComparison.Ordinal)
                || !ArrSettingsJson.ValueEquals<ArrServiceSettings>(stored.SettingsJson, changed.SettingsJson))
                events.HoldingsChanged(id);
            return AddonResult.Json(await views.InstanceAsync(changed, cancellationToken).ConfigureAwait(false));
        }, ArrAnswers.NotFound, ArrAnswers.InstanceTries);
    }

    /// <summary>Its targets go with it. Open unmonitor duties, a cleanup run or an executing deletion refuse it.</summary>
    public Task<AddonResult> DeleteAsync(Guid id, CancellationToken cancellationToken) => ArrAnswers.RunAsync(async () =>
    {
        await services.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
        return AddonResult.NoContent();
    }, ArrAnswers.NotFound, ArrAnswers.InstanceTries);

    /// <summary>The old secret stops working at once.</summary>
    public Task<AddonResult> RenewWebhookSecretAsync(Guid id, Guid actorId, CancellationToken cancellationToken) => ArrAnswers.RunAsync(async () =>
    {
        var secret = await services.IssueWebhookSecretAsync(id, new ServiceSecretAudit(SecretIssuedAudit, actorId), cancellationToken).ConfigureAwait(false);
        return AddonResult.Json(new ArrWebhookSecret(secret));
    }, ArrAnswers.NotFound, ArrAnswers.InstanceTries);

    public async Task<AddonResult> ListLibraryCoverageAsync(CancellationToken cancellationToken)
    {
        var instances = await services.ListInstancesAsync(cancellationToken).ConfigureAwait(false);
        var libraries = await services.ListKindLibrariesAsync(cancellationToken).ConfigureAwait(false);
        var coverage = await ownership.GetLibraryCoverageAsync(instances, libraries, cancellationToken).ConfigureAwait(false);
        return AddonResult.Json(coverage.Select(c => new ArrLibraryCoverageView(c.LibraryId, c.Kind, c.InstanceIds, c.Complete)).ToList());
    }
}

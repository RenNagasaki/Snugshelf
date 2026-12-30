using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Services;

/// <summary>
/// <see cref="IAddonServices"/> of one addon (decision 1 of plan <c>m8-ext-requests-managers</c>), bound to its id in
/// <c>AddonServiceProviderFactory</c> like <c>IAddonSecrets</c>; every member works on rows of that addon only.
/// The writing members throw inside <see cref="AddonTransactionScope"/>.
/// </summary>
public sealed class AddonServices(AddonContext context, AddonServiceStore store) : IAddonServices
{
    private string AddonId => context.Id;

    public Task<IReadOnlyList<ServiceRecord>> ListAsync(string? kind, CancellationToken cancellationToken) =>
        store.ListAsync(AddonId, kind, cancellationToken);

    public Task<ServiceRecord?> GetAsync(Guid id, CancellationToken cancellationToken) => store.GetAsync(AddonId, id, cancellationToken);

    public Task<ServiceRecord> CreateAsync(ServiceInput input, CancellationToken cancellationToken) =>
        Writing().CreateAsync(AddonId, input, cancellationToken);

    public Task<ServiceCreated> CreateAsync(ServiceInput input, ServiceSecretAudit audit, CancellationToken cancellationToken) =>
        Writing().CreateAsync(AddonId, input, audit, cancellationToken);

    public Task<ServiceRecord> UpdateAsync(Guid id, ServiceInput input, long expectedVersion, CancellationToken cancellationToken) =>
        Writing().UpdateAsync(AddonId, id, input, expectedVersion, cancellationToken);

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken) => Writing().DeleteAsync(AddonId, id, cancellationToken);

    public Task<string?> ReadSecretAsync(Guid id, CancellationToken cancellationToken) => store.ReadSecretAsync(AddonId, id, cancellationToken);

    public Task<string> IssueWebhookSecretAsync(Guid id, CancellationToken cancellationToken) =>
        Writing().IssueWebhookSecretAsync(AddonId, id, cancellationToken);

    public Task<string> IssueWebhookSecretAsync(Guid id, ServiceSecretAudit audit, CancellationToken cancellationToken) =>
        Writing().IssueWebhookSecretAsync(AddonId, id, audit, cancellationToken);

    public Task<IReadOnlyList<ServiceLibrary>> ListLibrariesAsync(CancellationToken cancellationToken) => store.ListLibrariesAsync(cancellationToken);

    public Task<IReadOnlyList<ServiceTargetRecord>> ListTargetsAsync(Guid serviceId, CancellationToken cancellationToken) =>
        store.ListTargetsAsync(AddonId, serviceId, cancellationToken);

    public Task<ServiceTargetRecord> CreateTargetAsync(Guid serviceId, ServiceTargetInput input, CancellationToken cancellationToken) =>
        Writing().CreateTargetAsync(AddonId, serviceId, input, cancellationToken);

    public Task<ServiceTargetRecord> UpdateTargetAsync(Guid serviceId, Guid targetId, ServiceTargetInput input, long expectedVersion,
        CancellationToken cancellationToken) =>
        Writing().UpdateTargetAsync(AddonId, serviceId, targetId, input, expectedVersion, cancellationToken);

    public Task DeleteTargetAsync(Guid serviceId, Guid targetId, CancellationToken cancellationToken) =>
        Writing().DeleteTargetAsync(AddonId, serviceId, targetId, cancellationToken);

    private AddonServiceStore Writing()
    {
        AddonTransactionScope.ThrowIfActive();
        return store;
    }
}

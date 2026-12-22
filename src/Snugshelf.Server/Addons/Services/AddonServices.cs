using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Server.Addons.Services;

/// <summary>
/// <see cref="IAddonServices"/> of one addon (decision 1 of plan <c>m8-ext-requests-managers</c>), bound to its id in
/// <c>AddonServiceProviderFactory</c> like <c>IAddonSecrets</c>; every member works on rows of that addon only.
/// </summary>
public sealed class AddonServices(AddonContext context, AddonServiceStore store) : IAddonServices
{
    private string AddonId => context.Id;

    public Task<IReadOnlyList<ServiceRecord>> ListAsync(string? kind, CancellationToken cancellationToken) =>
        store.ListAsync(AddonId, kind, cancellationToken);

    public Task<ServiceRecord?> GetAsync(Guid id, CancellationToken cancellationToken) => store.GetAsync(AddonId, id, cancellationToken);

    public Task<ServiceRecord> CreateAsync(ServiceInput input, CancellationToken cancellationToken) =>
        store.CreateAsync(AddonId, input, cancellationToken);

    public Task<ServiceRecord> UpdateAsync(Guid id, ServiceInput input, long expectedVersion, CancellationToken cancellationToken) =>
        store.UpdateAsync(AddonId, id, input, expectedVersion, cancellationToken);

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken) => store.DeleteAsync(AddonId, id, cancellationToken);

    public Task<string?> ReadSecretAsync(Guid id, CancellationToken cancellationToken) => store.ReadSecretAsync(AddonId, id, cancellationToken);

    public Task<string> IssueWebhookSecretAsync(Guid id, CancellationToken cancellationToken) =>
        store.IssueWebhookSecretAsync(AddonId, id, cancellationToken);

    public Task<IReadOnlyList<ServiceTargetRecord>> ListTargetsAsync(Guid serviceId, CancellationToken cancellationToken) =>
        store.ListTargetsAsync(AddonId, serviceId, cancellationToken);

    public Task<ServiceTargetRecord> CreateTargetAsync(Guid serviceId, ServiceTargetInput input, CancellationToken cancellationToken) =>
        store.CreateTargetAsync(AddonId, serviceId, input, cancellationToken);

    public Task<ServiceTargetRecord> UpdateTargetAsync(Guid serviceId, Guid targetId, ServiceTargetInput input, long expectedVersion,
        CancellationToken cancellationToken) =>
        store.UpdateTargetAsync(AddonId, serviceId, targetId, input, expectedVersion, cancellationToken);

    public Task DeleteTargetAsync(Guid serviceId, Guid targetId, CancellationToken cancellationToken) =>
        store.DeleteTargetAsync(AddonId, serviceId, targetId, cancellationToken);
}

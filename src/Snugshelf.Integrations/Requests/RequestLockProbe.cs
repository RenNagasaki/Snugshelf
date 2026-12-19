using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Integrations.Requests;

/// <summary>The request operation a <see cref="IRequestLockProbe"/> point belongs to.</summary>
internal enum RequestLockOperation
{
    Create,
    Approve,
    Retry,
    Send,
    Cancel,
}

/// <summary>Where an operation stands at a probe point; <see cref="RequestId"/> is <c>null</c> for a create.</summary>
internal sealed record RequestLockProbeContext(RequestLockOperation Operation, DiscoverKind Kind, CatalogueId CatalogueId, Guid? RequestId);

/// <summary>
/// Test seam of the request locks (scope 6 of the plan "Neutral core tables"): <see cref="AfterResolveAsync"/> runs after
/// the target is resolved and before the locks are taken, <see cref="BeforeInsertAsync"/> under the locks after the
/// duplicate and season checks, right before the insert or write. Production registers <see cref="NoRequestLockProbe"/>.
/// </summary>
internal interface IRequestLockProbe
{
    Task AfterResolveAsync(RequestLockProbeContext context, CancellationToken cancellationToken);

    Task BeforeInsertAsync(RequestLockProbeContext context, CancellationToken cancellationToken);
}

internal sealed class NoRequestLockProbe : IRequestLockProbe
{
    public Task AfterResolveAsync(RequestLockProbeContext context, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task BeforeInsertAsync(RequestLockProbeContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Integrations;

/// <summary>
/// A module that reacts to a change of an *arr instance inside the transaction of <c>ArrInstanceService</c> (D145), like
/// <c>IItemPurgeParticipant</c> for purges. It lives in <c>Data</c> because it works in that context and transaction.
/// The service takes the keys of all participants in <c>JobLockKeys</c> rank order before the transaction, holds them
/// until after the commit and saves after all participants. Participants never save themselves.
/// </summary>
public interface IArrInstanceChangeParticipant
{
    /// <summary>Lock keys from <c>JobLockKeys</c> this participant needs for <paramref name="change"/>. Read only.</summary>
    IReadOnlyList<string> LockKeys(ArrInstanceChange change);

    /// <summary>Applies the module's reaction. A non-null code refuses the change (409 with that code), nothing is saved.</summary>
    Task<string?> ApplyAsync(SnugshelfDbContext db, ArrInstanceChange change, DateTimeOffset now, CancellationToken cancellationToken);
}

public enum ArrInstanceChangeKind
{
    Created,
    Updated,
    Deleted,
}

/// <summary>
/// One change of an instance. For <see cref="ArrInstanceChangeKind.Updated"/> the flags tell what changed;
/// a change of name, API key or webhook secret is not an ownership change and reaches no participant.
/// </summary>
public sealed record ArrInstanceChange(
    ArrInstanceChangeKind Change,
    Guid InstanceId,
    ArrKind Kind,
    bool BaseUrlChanged = false,
    bool PathMappingsChanged = false,
    bool RemoveEntryAfterDeleteChanged = false)
{
    /// <summary>Does the change affect which instance owns which file, or how deletion through it behaves?</summary>
    public bool AffectsOwnership =>
        Change != ArrInstanceChangeKind.Updated || BaseUrlChanged || PathMappingsChanged || RemoveEntryAfterDeleteChanged;
}

public static class ArrInstanceChangeParticipants
{
    public static IServiceCollection AddArrInstanceChangeParticipant<T>(this IServiceCollection services)
        where T : class, IArrInstanceChangeParticipant
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IArrInstanceChangeParticipant, T>());
        return services;
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Data.Integrations;

/// <summary>
/// A module that reacts to a change of an <c>ExternalService</c> inside the transaction of the service's owner (D145;
/// today <c>ArrInstanceService</c>), like <c>IItemPurgeParticipant</c> for purges. It lives in <c>Data</c> because it
/// works in that context and transaction. The owner takes the keys of all participants in <c>JobLockKeys</c> rank order
/// before the transaction, holds them until after the commit and saves after all participants. Participants never save
/// themselves.
/// </summary>
public interface IExternalServiceChangeParticipant
{
    /// <summary>Lock keys from <c>JobLockKeys</c> this participant needs for <paramref name="change"/>. Read only.</summary>
    IReadOnlyList<string> LockKeys(ExternalServiceChange change);

    /// <summary>Applies the module's reaction. A non-null code refuses the change (409 with that code), nothing is saved.</summary>
    Task<string?> ApplyAsync(SnugshelfDbContext db, ExternalServiceChange change, DateTimeOffset now, CancellationToken cancellationToken);
}

public enum ExternalServiceChangeKind
{
    Created,
    Updated,
    Deleted,
}

/// <summary>
/// One change of a service. For <see cref="ExternalServiceChangeKind.Updated"/> the flags tell what changed;
/// a change of name, secret or webhook secret is not an ownership change and reaches no participant.
/// </summary>
/// <param name="AddonId">The owning addon (<c>ExternalService.AddonId</c>).</param>
/// <param name="Kind">The addon's kind string (<c>ExternalService.Kind</c>).</param>
/// <param name="ContentKind">What the service fills, <c>null</c> when it fills no library.</param>
/// <param name="SettingsChanged">The settings differ as parsed values (never compared as stored text).</param>
public sealed record ExternalServiceChange(
    ExternalServiceChangeKind Change,
    Guid ServiceId,
    string AddonId,
    string Kind,
    ContentKind? ContentKind,
    bool BaseUrlChanged = false,
    bool SettingsChanged = false)
{
    /// <summary>Does the change affect which service owns which file, or how deletion through it behaves?</summary>
    public bool AffectsOwnership => Change != ExternalServiceChangeKind.Updated || BaseUrlChanged || SettingsChanged;
}

public static class ExternalServiceChangeParticipants
{
    public static IServiceCollection AddExternalServiceChangeParticipant<T>(this IServiceCollection services)
        where T : class, IExternalServiceChangeParticipant
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExternalServiceChangeParticipant, T>());
        return services;
    }
}

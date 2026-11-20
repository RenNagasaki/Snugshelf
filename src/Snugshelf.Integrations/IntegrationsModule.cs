using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Integrations;

namespace Snugshelf.Integrations;

/// <summary>
/// DI des Moduls <c>Integrations</c> (M1 Welle 1, Plan <c>arr</c>): *arr-Client, <c>IPathMapper</c>, <c>IArrDateAdded</c>.
/// Bis dahin liefert <see cref="NoArrDateAdded"/> nichts, damit der Scanner ohne *arr läuft.
/// </summary>
public static class IntegrationsModule
{
    public static IServiceCollection AddSnugshelfIntegrations(this IServiceCollection services)
    {
        services.AddSingleton<IArrDateAdded, NoArrDateAdded>();
        return services;
    }
}

/// <summary>Platzhalter bis zum Plan <c>arr</c>: keine Instanz, keine Daten.</summary>
public sealed class NoArrDateAdded : IArrDateAdded
{
    public Task<IReadOnlyDictionary<string, DateTimeOffset>> GetByPathAsync(Guid arrInstanceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>>(new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal));
}

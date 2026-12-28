using System.Collections.Frozen;
using Snugshelf.Server.Addons.FirstParty;

namespace Snugshelf.Server.Addons.Legacy;

/// <summary>
/// The operations the host declares in its own API for a first-party addon to answer (contract 1.8.0,
/// <c>IFirstPartyBuilder.HandleLegacy</c>); the loader hands them to the contribution check.
/// </summary>
public interface ILegacyOperations
{
    /// <summary>The operation ids declared for exactly <paramref name="addonId"/>, empty without any.</summary>
    IReadOnlySet<string> For(string addonId);
}

public sealed class NoLegacyOperations : ILegacyOperations
{
    private static readonly HashSet<string> None = [];

    public IReadOnlySet<string> For(string addonId) => None;
}

/// <summary>
/// The operations of every registered <see cref="ILegacyEndpoints"/> with their one owner; throws for an owner outside
/// <c>snugshelf.*</c> and for an operation declared twice.
/// </summary>
public sealed class LegacyOperations : ILegacyOperations
{
    private readonly FrozenDictionary<string, (string AddonId, LegacyOperation Operation)> _byId;
    private readonly FrozenDictionary<string, IReadOnlySet<string>> _byAddon;

    public LegacyOperations(IEnumerable<ILegacyEndpoints> endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var byId = new Dictionary<string, (string, LegacyOperation)>(StringComparer.Ordinal);
        foreach (var declared in endpoints)
        {
            if (!FirstPartyBundleContents.IsFirstPartyId(declared.AddonId))
                throw new InvalidOperationException($"Legacy operations are declared for '{declared.AddonId}', which is no first-party addon.");
            foreach (var operation in declared.Operations)
            {
                if (!byId.TryAdd(operation.Id, (declared.AddonId, operation)))
                    throw new InvalidOperationException($"The legacy operation '{operation.Id}' is declared twice.");
            }
        }
        _byId = byId.ToFrozenDictionary(StringComparer.Ordinal);
        _byAddon = _byId.GroupBy(o => o.Value.AddonId, StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, IReadOnlySet<string> (g) => g.Select(o => o.Key).ToFrozenSet(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    public IReadOnlySet<string> For(string addonId) => _byAddon.TryGetValue(addonId, out var operations) ? operations : FrozenSet<string>.Empty;

    /// <summary>The declared operation and the addon that answers it; throws for an undeclared one.</summary>
    public (string AddonId, LegacyOperation Operation) Get(string operationId) =>
        _byId.TryGetValue(operationId, out var declared)
            ? declared
            : throw new InvalidOperationException($"No ILegacyEndpoints declares the operation '{operationId}'.");
}

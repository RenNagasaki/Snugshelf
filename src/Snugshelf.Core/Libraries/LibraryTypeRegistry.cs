using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Core.Libraries;

/// <summary>
/// The library types of this start (contract 1.3.0, D168): the types of first-party addons, the built-in types,
/// then the types of all other addons (addons by id, types in registration order), each as the host adapter's
/// <see cref="ILibraryTypeHandler"/>. Frozen once right after start step 8a; every member throws <see cref="InvalidOperationException"/> before that, so a consumer
/// reads it on use, never in a constructor. A type whose addon is disabled while the server runs stays registered until
/// the next start (decision 5); a type not registered at this start is unavailable (ADDONS.md 9.2).
/// </summary>
public interface ILibraryTypeRegistry
{
    bool IsFrozen { get; }

    /// <summary>Every registered type in registry order.</summary>
    IReadOnlyList<ILibraryTypeHandler> All { get; }

    /// <summary>The item kinds of every registered type.</summary>
    IItemKinds Kinds { get; }

    /// <summary>The type of that name, <c>null</c> when it is not registered at this start.</summary>
    ILibraryTypeHandler? Find(string libraryType);

    bool IsRegistered(string libraryType);

    /// <summary>The content kind of a registered type (<see cref="LibraryContentKinds.Of"/>), <c>null</c> for none or an unregistered type.</summary>
    ContentKind? ContentKindOf(string libraryType);
}

/// <summary>The one <see cref="ILibraryTypeRegistry"/>, a singleton the host freezes after loading the addons.</summary>
public sealed class LibraryTypeRegistry : ILibraryTypeRegistry
{
    private Frozen? _frozen;

    public bool IsFrozen => Volatile.Read(ref _frozen) is not null;

    public IReadOnlyList<ILibraryTypeHandler> All => State.Handlers;

    public IItemKinds Kinds => State.Kinds;

    public ILibraryTypeHandler? Find(string libraryType)
    {
        ArgumentNullException.ThrowIfNull(libraryType);
        return State.ByName.GetValueOrDefault(libraryType);
    }

    public bool IsRegistered(string libraryType) => Find(libraryType) is not null;

    public ContentKind? ContentKindOf(string libraryType)
    {
        ArgumentNullException.ThrowIfNull(libraryType);
        return State.Content.GetValueOrDefault(libraryType);
    }

    /// <summary>
    /// Fixes the types of this start. Throws <see cref="InvalidOperationException"/> for a type name registered twice or
    /// an item kind registered with different descriptors (the addon loader refuses such addons, so only built-in types
    /// can reach it), and when called twice.
    /// </summary>
    public void Freeze(IReadOnlyList<ILibraryTypeHandler> handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        var byName = new Dictionary<string, ILibraryTypeHandler>(StringComparer.Ordinal);
        foreach (var handler in handlers)
        {
            ArgumentNullException.ThrowIfNull(handler);
            if (!byName.TryAdd(handler.LibraryType, handler))
                throw new InvalidOperationException($"Library type '{handler.LibraryType}' is registered twice.");
        }
        var frozen = new Frozen([.. handlers], byName, new ItemKindRegistry(handlers),
            handlers.ToDictionary(h => h.LibraryType, LibraryContentKinds.Of, StringComparer.Ordinal));
        if (Interlocked.CompareExchange(ref _frozen, frozen, null) is not null)
            throw new InvalidOperationException("The library types are frozen already.");
    }

    private Frozen State => Volatile.Read(ref _frozen)
        ?? throw new InvalidOperationException("The library types are read before start step 8a froze them.");

    private sealed record Frozen(
        IReadOnlyList<ILibraryTypeHandler> Handlers,
        IReadOnlyDictionary<string, ILibraryTypeHandler> ByName,
        IItemKinds Kinds,
        IReadOnlyDictionary<string, ContentKind?> Content);
}

/// <summary>Counters the library jobs (<c>scan</c>, <c>metadata-refresh</c>, <c>trickplay</c>) write into <c>Job.Result</c>.</summary>
public static class LibraryJobResults
{
    /// <summary>1 when the job's library has a type not registered at this start: the job succeeded without work (ADDONS.md 9.2).</summary>
    public const string TypeUnavailable = "typeUnavailable";

    /// <summary>New files of a scan the library type could not place (decision 8); they are not imported.</summary>
    public const string ParseErrors = "parseErrors";
}

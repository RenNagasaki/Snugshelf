using Snugshelf.Addons.Abstractions.Items;

namespace Snugshelf.Addons.Abstractions.Http;

/// <summary>An incoming request to an addon endpoint, as the host hands it over (no ASP.NET Core types).</summary>
public abstract class AddonRequest
{
    /// <summary>Values of the pattern's route parameters.</summary>
    public abstract IReadOnlyDictionary<string, string> RouteValues { get; }

    /// <summary>The caller's user id (every policy requires a signed-in principal).</summary>
    public abstract Guid UserId { get; }

    /// <summary>True when the caller acts as admin (an API key never does).</summary>
    public abstract bool IsAdmin { get; }

    /// <summary>The caller's view for <see cref="IItemQuery"/> and <see cref="ILibraryQuery"/>.</summary>
    public abstract AddonViewer Viewer { get; }

    /// <summary>The request language (BCP 47, for example <c>de</c>), English when the client sends none the server knows.</summary>
    public abstract string Language { get; }

    /// <summary>The addon's services in the scope of this request.</summary>
    public abstract IServiceProvider Services { get; }

    public abstract CancellationToken RequestAborted { get; }

    /// <summary>Every value of the query parameter <paramref name="name"/>; empty when absent.</summary>
    public abstract IReadOnlyList<string> GetQueryValues(string name);

    /// <summary>The first value of the query parameter <paramref name="name"/>, or <c>null</c>.</summary>
    public string? GetQuery(string name)
    {
        var values = GetQueryValues(name);
        return values.Count == 0 ? null : values[0];
    }

    /// <summary>Reads the JSON body with the host's serializer options; <c>null</c> for an empty body.</summary>
    public abstract ValueTask<T?> ReadJsonAsync<T>();
}

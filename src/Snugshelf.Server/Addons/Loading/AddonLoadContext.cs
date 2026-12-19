using System.Reflection;
using System.Runtime.Loader;

namespace Snugshelf.Server.Addons.Loading;

/// <summary>
/// One collectible context per addon (ADDONS.md 4.2, spike <c>tools/spikes/m8-addon-load-context.md</c>): the measured
/// shared list comes from the host's default context, every other assembly from the addon's folder. Without its own
/// context an addon would silently run the host's version of a private library.
/// </summary>
public sealed class AddonLoadContext(string addonId, string entryAssemblyPath)
    : AssemblyLoadContext("addon:" + addonId, isCollectible: true)
{
    /// <summary>Assemblies resolved from the default context (the measured list of the spike, plus the framework).</summary>
    public static IReadOnlyList<string> SharedNames { get; } =
    [
        "Snugshelf.Addons.Abstractions",
        "Microsoft.Extensions.DependencyInjection.Abstractions",
        "Microsoft.Extensions.Options",
        "Microsoft.Extensions.Primitives",
        "Microsoft.Extensions.Logging.Abstractions",
        "System.Text.Json",
    ];

    private static readonly HashSet<string> Shared = new(SharedNames, StringComparer.Ordinal);

    private readonly AssemblyDependencyResolver _resolver = new(entryAssemblyPath);

    public string EntryAssemblyPath { get; } = entryAssemblyPath;

    public static bool IsShared(string? name) => name is not null && Shared.Contains(name);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        ArgumentNullException.ThrowIfNull(assemblyName);
        if (IsShared(assemblyName.Name))
            return null;
        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path is null ? null : LoadFromAssemblyPath(path);
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
    }
}

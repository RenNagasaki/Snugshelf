using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;

namespace Spike.Host;

/// <summary>One context per addon: the shared set comes from the default context, everything else from the addon folder.</summary>
internal sealed class AddonLoadContext(string contextName, string mainAssemblyPath) : AssemblyLoadContext(contextName, isCollectible: false)
{
    public static readonly IReadOnlyList<string> SharedNames =
    [
        "Spike.Addons.Abstractions",
        "Microsoft.Extensions.DependencyInjection.Abstractions",
        "Microsoft.Extensions.Options",
        "Microsoft.Extensions.Primitives",
        "Microsoft.Extensions.Logging.Abstractions",
        "System.Text.Json",
    ];

    private readonly AssemblyDependencyResolver _resolver = new(mainAssemblyPath);

    public ConcurrentQueue<string> Requests { get; } = new();

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var simple = assemblyName.Name ?? "";
        Requests.Enqueue(simple);
        if (SharedNames.Contains(simple, StringComparer.Ordinal))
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

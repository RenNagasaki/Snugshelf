using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

namespace Snugshelf.Server.Addons.Loading;

/// <summary>
/// The shared assembly version check (work package scope item 3): an addon whose entry assembly or private assemblies
/// reference a shared assembly (<see cref="AddonLoadContext.SharedNames"/>) in a higher version than the host carries
/// would fail with an unreadable type load error (spike C8). Read from metadata, before anything of the addon loads.
/// </summary>
public static class SharedAssemblyCheck
{
    /// <summary>The first reference newer than the host's, as a readable reason; <c>null</c> when every reference fits.</summary>
    public static string? FindNewerReference(string folder, string entryAssembly, Func<string, Version?> hostVersion)
    {
        ArgumentNullException.ThrowIfNull(hostVersion);
        var files = new List<string> { Path.Combine(folder, entryAssembly) };
        files.AddRange(Directory.EnumerateFiles(folder, "*.dll")
            .Where(f => !string.Equals(Path.GetFileName(f), entryAssembly, StringComparison.Ordinal)
                && !AddonLoadContext.IsShared(Path.GetFileNameWithoutExtension(f)))
            .Order(StringComparer.Ordinal));
        foreach (var file in files)
        {
            foreach (var (name, version) in SharedReferences(file))
            {
                if (hostVersion(name) is { } host && version > host)
                    return $"{Path.GetFileName(file)} references {name} {version}, the server has {name} {host}.";
            }
        }
        return null;
    }

    /// <summary>The version of a shared assembly in the host's default context.</summary>
    public static Version? HostVersion(string name)
    {
        var loaded = AssemblyLoadContext.Default.Assemblies.FirstOrDefault(a => a.GetName().Name == name);
        if (loaded is not null)
            return loaded.GetName().Version;
        try
        {
            return AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(name)).GetName().Version;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static List<(string Name, Version Version)> SharedReferences(string file)
    {
        var result = new List<(string, Version)>();
        try
        {
            using var stream = File.OpenRead(file);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                return result;
            var metadata = pe.GetMetadataReader();
            foreach (var handle in metadata.AssemblyReferences)
            {
                var reference = metadata.GetAssemblyReference(handle);
                var name = metadata.GetString(reference.Name);
                if (AddonLoadContext.IsShared(name))
                    result.Add((name, reference.Version));
            }
        }
        catch (BadImageFormatException)
        {
            // A native library in the folder: no managed references to check.
        }
        return result;
    }
}

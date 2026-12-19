using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Spike.Host;

/// <summary>Finds forbidden assemblies behind a contract: transitive metadata references and public signatures.</summary>
internal static class ContractScan
{
    public static readonly IReadOnlyList<string> ForbiddenPrefixes = ["Microsoft.EntityFrameworkCore", "Snugshelf.Data"];

    public static bool IsForbidden(string name) => ForbiddenPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));

    /// <summary>Reference chains (root -> ... -> forbidden) found by following references among the given dlls.</summary>
    public static List<string> ForbiddenReferences(IEnumerable<string> roots, IEnumerable<string> searchDlls)
    {
        var byName = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var dll in searchDlls)
            byName.TryAdd(Path.GetFileNameWithoutExtension(dll), dll);
        var hits = new List<string>();
        foreach (var root in roots)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<(string Dll, string Chain)>();
            var rootName = Path.GetFileNameWithoutExtension(root);
            queue.Enqueue((root, rootName));
            seen.Add(rootName);
            while (queue.Count > 0)
            {
                var (dll, chain) = queue.Dequeue();
                foreach (var reference in References(dll))
                {
                    if (!seen.Add(reference))
                        continue;
                    var next = chain + " -> " + reference;
                    if (IsForbidden(reference))
                        hits.Add(next);
                    if (byName.TryGetValue(reference, out var nextDll))
                        queue.Enqueue((nextDll, next));
                }
            }
        }
        return hits;
    }

    private static IEnumerable<string> References(string dll)
    {
        using var stream = File.OpenRead(dll);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata)
            return [];
        var reader = pe.GetMetadataReader();
        return reader.AssemblyReferences.Select(h => reader.GetString(reader.GetAssemblyReference(h).Name)).ToList();
    }

    /// <summary>Public types and members whose signature names a type from a forbidden assembly.</summary>
    public static List<string> ForbiddenSignatures(Assembly assembly)
    {
        var hits = new List<string>();
        foreach (var type in assembly.GetExportedTypes())
        {
            Check(type.FullName ?? type.Name, type.BaseType, hits);
            foreach (var i in type.GetInterfaces())
                Check(type.Name, i, hits);
            foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                var where = type.Name + "." + member.Name;
                switch (member)
                {
                    case MethodInfo m:
                        Check(where, m.ReturnType, hits);
                        foreach (var p in m.GetParameters())
                            Check(where, p.ParameterType, hits);
                        break;
                    case ConstructorInfo c:
                        foreach (var p in c.GetParameters())
                            Check(where, p.ParameterType, hits);
                        break;
                    case PropertyInfo p:
                        Check(where, p.PropertyType, hits);
                        break;
                    case FieldInfo f:
                        Check(where, f.FieldType, hits);
                        break;
                    case EventInfo e:
                        Check(where, e.EventHandlerType, hits);
                        break;
                }
            }
        }
        return hits;
    }

    private static void Check(string where, Type? type, List<string> hits)
    {
        if (type is null)
            return;
        if (type.HasElementType)
        {
            Check(where, type.GetElementType(), hits);
            return;
        }
        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
                Check(where, argument, hits);
        }
        if (type.IsGenericParameter)
            return;
        var name = type.Assembly.GetName().Name ?? "";
        if (IsForbidden(name))
            hits.Add(where + " : " + type.Name + " (" + name + ")");
    }
}

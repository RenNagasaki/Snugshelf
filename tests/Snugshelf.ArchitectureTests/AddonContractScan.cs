using System.Reflection.PortableExecutable;
using Mono.Cecil;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Finds host assemblies behind the addon contract (ADDONS.md 11, scan shape of the spike m8-addon-load-context):
/// transitive assembly references and public signatures, read as metadata only, so no scanned assembly is loaded.
/// </summary>
public static class AddonContractScan
{
    public const string Abstractions = "Snugshelf.Addons.Abstractions";

    public static readonly IReadOnlyList<string> ForbiddenPrefixes =
    [
        "Microsoft.EntityFrameworkCore",
        "Microsoft.AspNetCore",
        "Npgsql",
        "Microsoft.Data.Sqlite",
        "SQLitePCLRaw",
        "Snugshelf.",
    ];

    public static bool IsForbidden(string assemblyName) =>
        !string.Equals(assemblyName, Abstractions, StringComparison.Ordinal)
        && ForbiddenPrefixes.Any(p => assemblyName.StartsWith(p, StringComparison.Ordinal));

    /// <summary>
    /// Reference chains (root -> ... -> forbidden) found by following assembly references through <paramref name="searchDlls"/>;
    /// the first dll of a name wins.
    /// </summary>
    public static IReadOnlyList<string> ForbiddenReferences(IEnumerable<string> roots, IEnumerable<string> searchDlls)
    {
        var byName = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var dll in searchDlls)
        {
            byName.TryAdd(Path.GetFileNameWithoutExtension(dll), dll);
        }

        var hits = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            var rootName = Path.GetFileNameWithoutExtension(root);
            var seen = new HashSet<string>(StringComparer.Ordinal) { rootName };
            var queue = new Queue<(string Dll, string Chain)>();
            queue.Enqueue((root, rootName));
            while (queue.Count > 0)
            {
                var (dll, chain) = queue.Dequeue();
                foreach (var reference in References(dll))
                {
                    if (!seen.Add(reference))
                    {
                        continue;
                    }

                    var next = chain + " -> " + reference;
                    if (IsForbidden(reference))
                    {
                        hits.Add(next);
                    }

                    if (byName.TryGetValue(reference, out var nextDll))
                    {
                        queue.Enqueue((nextDll, next));
                    }
                }
            }
        }

        return [.. hits];
    }

    /// <summary>Forbidden assemblies shipped in an addon folder, whether referenced or not.</summary>
    public static IReadOnlyList<string> ForbiddenFiles(string folder, string mainAssembly) =>
        [.. Directory.EnumerateFiles(folder, "*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .Where(n => !string.Equals(n, mainAssembly, StringComparison.Ordinal) && IsForbidden(n))
            .Order(StringComparer.Ordinal)];

    private static List<string> References(string dll)
    {
        using var stream = File.OpenRead(dll);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata)
        {
            return [];
        }

        var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        return [.. reader.AssemblyReferences.Select(h => reader.GetString(reader.GetAssemblyReference(h).Name))];
    }

    /// <summary>Visible types and members whose signature names a type of a forbidden assembly, as "Type.Member : Type (Assembly)".</summary>
    public static IReadOnlyList<string> ForbiddenSignatures(string assemblyPath)
    {
        using var assembly = AssemblyDefinition.ReadAssembly(assemblyPath);
        var hits = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in assembly.MainModule.GetTypes().Where(IsVisible))
        {
            var where = type.FullName;
            Check(where, type.BaseType, hits);
            foreach (var implemented in type.Interfaces)
            {
                Check(where, implemented.InterfaceType, hits);
            }

            CheckConstraints(where, type.GenericParameters, hits);
            foreach (var method in type.Methods.Where(IsVisible))
            {
                var member = type.Name + "." + method.Name;
                Check(member, method.ReturnType, hits);
                foreach (var parameter in method.Parameters)
                {
                    Check(member, parameter.ParameterType, hits);
                }

                CheckConstraints(member, method.GenericParameters, hits);
            }

            foreach (var field in type.Fields.Where(f => f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly))
            {
                Check(type.Name + "." + field.Name, field.FieldType, hits);
            }

            // Accessors are covered as methods; a property or event type alone can still name a forbidden type.
            foreach (var property in type.Properties.Where(p => IsVisibleAccessor(p.GetMethod) || IsVisibleAccessor(p.SetMethod)))
            {
                Check(type.Name + "." + property.Name, property.PropertyType, hits);
            }

            foreach (var @event in type.Events.Where(e => IsVisibleAccessor(e.AddMethod) || IsVisibleAccessor(e.RemoveMethod)))
            {
                Check(type.Name + "." + @event.Name, @event.EventType, hits);
            }
        }

        return [.. hits];
    }

    private static bool IsVisible(TypeDefinition type)
    {
        for (var current = type; current is not null; current = current.DeclaringType)
        {
            var visible = current.IsPublic || current.IsNestedPublic || current.IsNestedFamily || current.IsNestedFamilyOrAssembly;
            if (!visible)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsVisible(MethodDefinition method) => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;

    private static bool IsVisibleAccessor(MethodDefinition? accessor) => accessor is not null && IsVisible(accessor);

    private static void CheckConstraints(string where, IEnumerable<GenericParameter> parameters, SortedSet<string> hits)
    {
        foreach (var parameter in parameters)
        {
            foreach (var constraint in parameter.Constraints)
            {
                Check(where, constraint.ConstraintType, hits);
            }
        }
    }

    private static void Check(string where, TypeReference? type, SortedSet<string> hits)
    {
        switch (type)
        {
            case null or GenericParameter:
                return;
            case GenericInstanceType generic:
                foreach (var argument in generic.GenericArguments)
                {
                    Check(where, argument, hits);
                }

                Check(where, generic.ElementType, hits);
                return;
            case IModifierType modified:
                Check(where, modified.ModifierType, hits);
                Check(where, modified.ElementType, hits);
                return;
            case TypeSpecification specification:
                Check(where, specification.ElementType, hits);
                return;
        }

        var name = AssemblyOf(type);
        if (name is not null && IsForbidden(name))
        {
            hits.Add(where + " : " + type.Name + " (" + name + ")");
        }
    }

    private static string? AssemblyOf(TypeReference type)
    {
        var outer = type;
        while (outer.DeclaringType is not null)
        {
            outer = outer.DeclaringType;
        }

        // Types of the scanned module itself have a ModuleDefinition scope and never count.
        return outer.Scope is AssemblyNameReference reference ? reference.Name : null;
    }
}

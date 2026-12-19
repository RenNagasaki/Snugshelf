using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Findet direkte Lesezugriffe auf Items (<c>SnugshelfDbContext.Items</c> oder <c>Set&lt;Item&gt;()</c>) in der IL. Gemeldet
/// wird der äußerste Typ, damit Lambdas, Iteratoren und async-Zustandsautomaten ihrer Klasse zugerechnet werden.
/// </summary>
public static class ItemQueryScanner
{
    private const string Context = "Snugshelf.Data.SnugshelfDbContext";
    private const string ItemType = "Snugshelf.Core.Entities.Item";

    /// <summary>Äußere Typnamen mit direktem Zugriff, je einmal.</summary>
    public static IReadOnlySet<string> Scan(string assemblyPath, Func<TypeDefinition, bool>? typeFilter = null)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(assemblyPath)!);
        using var assembly = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters { AssemblyResolver = resolver });

        var hits = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in assembly.MainModule.GetTypes())
        {
            if (typeFilter is not null && !typeFilter(type))
            {
                continue;
            }

            foreach (var method in type.Methods.Where(m => m.HasBody))
            {
                if (method.Body.Instructions.Any(IsItemAccess))
                {
                    hits.Add(Outermost(type).FullName);
                }
            }
        }

        return hits;
    }

    private static bool IsItemAccess(Instruction instruction)
    {
        if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt) || instruction.Operand is not MethodReference target)
        {
            return false;
        }

        if (target.Name == "get_Items" && target.DeclaringType.FullName == Context)
        {
            return true;
        }

        return target.Name == "Set"
            && target is GenericInstanceMethod generic
            && generic.GenericArguments.Count == 1
            && generic.GenericArguments[0].FullName == ItemType;
    }

    private static TypeDefinition Outermost(TypeDefinition type)
    {
        while (type.DeclaringType is not null)
        {
            type = type.DeclaringType;
        }

        return type;
    }
}

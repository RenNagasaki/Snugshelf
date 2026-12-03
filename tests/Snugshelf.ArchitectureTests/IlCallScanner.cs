using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Snugshelf.ArchitectureTests;

/// <summary>Reads the calls of an assembly from its IL (call, callvirt, newobj, ldftn, ldvirtftn).</summary>
public static class IlCallScanner
{
    /// <summary>Returns one entry per call whose target matches: calling type and method, then the target.</summary>
    public static IReadOnlyList<string> Scan(string assemblyPath, Func<MethodReference, bool> isHit, Func<TypeDefinition, bool>? typeFilter = null)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(assemblyPath)!);
        using var assembly = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters { AssemblyResolver = resolver });

        var hits = new List<string>();
        foreach (var type in assembly.MainModule.GetTypes())
        {
            if (typeFilter is not null && !typeFilter(type))
            {
                continue;
            }

            foreach (var method in type.Methods.Where(m => m.HasBody))
            {
                foreach (var instruction in method.Body.Instructions)
                {
                    if (instruction.OpCode.Code is Code.Call or Code.Callvirt or Code.Newobj or Code.Ldftn or Code.Ldvirtftn
                        && instruction.Operand is MethodReference target
                        && isHit(target))
                    {
                        hits.Add($"{type.FullName}.{method.Name} → {target.DeclaringType.FullName}.{target.Name}");
                    }
                }
            }
        }

        return hits;
    }
}

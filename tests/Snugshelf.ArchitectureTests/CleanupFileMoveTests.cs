using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Lösch-Regeln verschieben nur über <c>ILibraryFileSystem.RenameNoReplace</c> (Plan <c>m4-actions</c>, Review H-7, Re-Review
/// R-M7): <c>File.Move</c>/<c>Directory.Move</c> kopieren unter Unix bei EXDEV und löschen dann das Original, <c>rename(2)</c>
/// überschreibt still. In <c>Snugshelf.Cleanup</c> darf deshalb kein Aufruf zum Verschieben, Kopieren oder Ersetzen stehen.
/// </summary>
public class CleanupFileMoveTests
{
    /// <summary>Verbotene Methoden als <c>Typ::Name</c>.</summary>
    public static readonly IReadOnlySet<string> Forbidden = new HashSet<string>(StringComparer.Ordinal)
    {
        "System.IO.File::Move", "System.IO.File::Copy", "System.IO.File::Replace", "System.IO.Directory::Move",
        "System.IO.FileInfo::MoveTo", "System.IO.FileInfo::CopyTo", "System.IO.FileInfo::Replace", "System.IO.DirectoryInfo::MoveTo",
    };

    /// <summary>Äußere Typen mit verbotenem Aufruf, samt Methode.</summary>
    public static IReadOnlyList<string> Scan(string assemblyPath, Func<TypeDefinition, bool>? typeFilter = null)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(assemblyPath)!);
        using var assembly = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters { AssemblyResolver = resolver });
        var hits = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in assembly.MainModule.GetTypes().Where(t => typeFilter is null || typeFilter(t)))
        {
            foreach (var method in type.Methods.Where(m => m.HasBody))
            {
                foreach (var instruction in method.Body.Instructions)
                {
                    if (instruction.OpCode.Code is Code.Call or Code.Callvirt or Code.Ldftn
                        && instruction.Operand is MethodReference target
                        && Forbidden.Contains(target.DeclaringType.FullName + "::" + target.Name))
                    {
                        var outer = type;
                        while (outer.DeclaringType is not null)
                        {
                            outer = outer.DeclaringType;
                        }

                        hits.Add(outer.FullName + " → " + target.DeclaringType.Name + "." + target.Name);
                    }
                }
            }
        }

        return [.. hits];
    }

    [Fact]
    public void Cleanup_never_moves_copies_or_replaces_files_through_System_IO()
    {
        Assert.Empty(Scan(ArchitectureRules.AssemblyPath("Snugshelf.Cleanup")));
    }

    [Fact]
    public void The_scan_finds_move_and_copy_also_inside_lambdas()
    {
        var hits = Scan(typeof(CleanupFileMoveTests).Assembly.Location, t => t.FullName.StartsWith("Snugshelf.ArchitectureTests.CleanupFileMoveTests/Mover", StringComparison.Ordinal));

        Assert.Equal(
            [
                "Snugshelf.ArchitectureTests.CleanupFileMoveTests → Directory.Move",
                "Snugshelf.ArchitectureTests.CleanupFileMoveTests → File.Copy",
                "Snugshelf.ArchitectureTests.CleanupFileMoveTests → File.Move",
            ],
            hits);
    }

    /// <summary>Verstößt absichtlich, wird nie ausgeführt (Selbsttest des Scanners).</summary>
    private static class Mover
    {
        public static void Move(string a, string b) => File.Move(a, b);

        public static Action Later(string a, string b) => () => Directory.Move(a, b);

        public static Func<Task> Async(string a, string b) => async () =>
        {
            await Task.Yield();
            File.Copy(a, b);
        };
    }
}

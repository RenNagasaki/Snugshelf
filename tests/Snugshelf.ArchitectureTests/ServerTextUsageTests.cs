using Mono.Cecil;
using Mono.Cecil.Cil;
using Snugshelf.Server.Localization;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Every server text key is used (VIEWS.md 9, acceptance criterion of plan m8-server-views): the <c>TextKeys</c>
/// constants are inlined as string literals at each use, so a key counts as used when its text is a string literal in the
/// IL of a Snugshelf assembly. <c>problems.&lt;code&gt;</c> keys are looked up by prefix (<c>LocalizedProblems</c>), so they
/// count as used when the problem code itself is a literal; <c>library_types.&lt;name&gt;</c> keys likewise when the
/// library type name is (<c>LibraryTypeListing</c>). Provider label keys (<c>metadata_providers.</c>,
/// <c>catalogue_providers.</c>, <c>catalogue_lists.</c>, <c>catalogue_groups.</c>) are composed at run time from a
/// built-in provider's id and the label keys it declares (D169), so the IL scan cannot see them and skips them.
/// </summary>
public sealed class ServerTextUsageTests
{
    private const string ProblemPrefix = "problems.";
    private const string LibraryTypePrefix = "library_types.";

    private static readonly string[] ProviderLabelPrefixes = ["metadata_providers.", "catalogue_providers.", "catalogue_lists.", "catalogue_groups."];

    [Fact]
    public void Every_server_text_key_is_used()
    {
        var catalogue = ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly);
        var literals = StringLiterals(Path.GetDirectoryName(typeof(ServerTextCatalogue).Assembly.Location)!);

        var unused = catalogue.Texts.Values.SelectMany(t => t.Keys).Distinct(StringComparer.Ordinal)
            .Where(key => !ProviderLabelPrefixes.Any(p => key.StartsWith(p, StringComparison.Ordinal)) && !literals.Contains(Literal(key)))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Empty(unused);
    }

    private static string Literal(string key)
    {
        foreach (var prefix in (string[])[ProblemPrefix, LibraryTypePrefix])
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
                return key[prefix.Length..];
        }
        return key;
    }

    [Fact]
    public void The_scan_sees_a_constant_used_in_the_server_and_a_problem_code_of_another_assembly()
    {
        var literals = StringLiterals(Path.GetDirectoryName(typeof(ServerTextCatalogue).Assembly.Location)!);

        Assert.Contains(TextKeys.CommonEmptyShelf, literals);
        Assert.Contains("social.block_self", literals);
        Assert.DoesNotContain("view.other.not_a_key", literals);
    }

    /// <summary>Every <c>ldstr</c> operand in the Snugshelf assemblies of <paramref name="directory"/>.</summary>
    private static HashSet<string> StringLiterals(string directory)
    {
        var literals = new HashSet<string>(StringComparer.Ordinal);
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(directory);
        foreach (var path in Directory.EnumerateFiles(directory, "Snugshelf.*.dll").Where(p => !Path.GetFileName(p).Contains("Tests", StringComparison.Ordinal)))
        {
            using var assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = resolver });
            foreach (var method in assembly.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
            {
                foreach (var instruction in method.Body.Instructions)
                {
                    if (instruction.OpCode.Code == Code.Ldstr && instruction.Operand is string text)
                        literals.Add(text);
                }
            }
        }
        return literals;
    }
}

using Snugshelf.Server.Localization;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Every server text key is used (VIEWS.md 9, acceptance criterion of plan m8-server-views): the <c>TextKeys</c>
/// constants are inlined as string literals at each use, so a key counts as used when its text is a string literal in the
/// IL of a non-test Snugshelf assembly. A default problem text <c>problems.&lt;code&gt;</c> is looked up by code
/// (<c>LocalizedProblems</c>), so it counts as used when its code is a line of <c>ProblemCodes.inventory.txt</c> and itself
/// a literal; any other <c>problems.</c> key (a site key, <c>problems.http</c>) only as the complete literal (D173).
/// <c>library_types.&lt;name&gt;</c> keys count when the library type name is a literal (<c>LibraryTypeListing</c>). Provider
/// label keys (<c>metadata_providers.</c>, <c>catalogue_providers.</c>, <c>catalogue_lists.</c>, <c>catalogue_groups.</c>)
/// are composed at run time from a built-in provider's id and the label keys it declares (D169), so the IL scan cannot
/// see them and skips them.
/// </summary>
public sealed class ServerTextUsageTests
{
    private const string LibraryTypePrefix = "library_types.";

    private static readonly string[] ProviderLabelPrefixes = ["metadata_providers.", "catalogue_providers.", "catalogue_lists.", "catalogue_groups."];

    [Fact]
    public void Every_server_text_key_is_used()
    {
        var catalogue = ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly);
        var inventory = ProblemTexts.LoadInventory().Select(l => l.Code).ToHashSet(StringComparer.Ordinal);

        Assert.Empty(UnusedKeys(catalogue.Texts.Values.SelectMany(t => t.Keys), ProblemTexts.ServerLiterals(), inventory));
    }

    [Fact]
    public void A_default_problem_text_needs_an_inventory_code_and_a_site_key_its_complete_literal()
    {
        string[] keys =
        [
            "problems.listed.code", "problems.unlisted.code", "problems.listed.code.site_variant", "problems.listed.code.other_variant",
            "problems.http", "library_types.books", "view.core.title",
        ];
        HashSet<string> literals = ["listed.code", "unlisted.code", "problems.listed.code.site_variant", "problems.http", "books", "view.core.title"];

        Assert.Equal(["problems.listed.code.other_variant", "problems.unlisted.code"], UnusedKeys(keys, literals, new HashSet<string>(["listed.code"], StringComparer.Ordinal)));
    }

    [Fact]
    public void The_scan_sees_a_constant_used_in_the_server_and_a_problem_code_of_another_assembly()
    {
        var literals = ProblemTexts.ServerLiterals();

        Assert.Contains(TextKeys.CommonEmptyShelf, literals);
        Assert.Contains("social.block_self", literals);
        Assert.DoesNotContain("view.other.not_a_key", literals);
    }

    private static List<string> UnusedKeys(IEnumerable<string> keys, IReadOnlySet<string> literals, IReadOnlySet<string> inventory) =>
        [.. keys.Distinct(StringComparer.Ordinal)
            .Where(key => !ProviderLabelPrefixes.Any(p => key.StartsWith(p, StringComparison.Ordinal)) && !IsUsed(key, literals, inventory))
            .Order(StringComparer.Ordinal)];

    private static bool IsUsed(string key, IReadOnlySet<string> literals, IReadOnlySet<string> inventory)
    {
        if (key.StartsWith(ProblemTexts.Prefix, StringComparison.Ordinal) && inventory.Contains(key[ProblemTexts.Prefix.Length..]))
            return literals.Contains(key[ProblemTexts.Prefix.Length..]);
        if (key.StartsWith(LibraryTypePrefix, StringComparison.Ordinal) && literals.Contains(key[LibraryTypePrefix.Length..]))
            return true;
        return literals.Contains(key);
    }
}

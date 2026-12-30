using System.Text.RegularExpressions;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Where <c>src</c> names something: identifiers and string literals of C# files (comments do not count) and JSON files,
/// without build output. The allowed files are grouped by reason; an entry ending in <c>/</c> is a folder.
/// </summary>
internal static class NameMentions
{
    public static void AssertOnlyIn(Regex name, IReadOnlyDictionary<string, string[]> allowed)
    {
        var violations = Violations(Find(name), allowed);

        Assert.True(violations.Count == 0, string.Join('\n', violations));
    }

    /// <summary>A mention outside the entries, an entry without a mention and a file covered by two entries.</summary>
    public static List<string> Violations(IReadOnlyList<(string File, int Line)> mentions, IReadOnlyDictionary<string, string[]> allowed)
    {
        var entries = allowed.Values.SelectMany(e => e).ToList();
        return
        [
            .. mentions.Where(m => !entries.Any(e => Covers(e, m.File))).Select(m => $"not listed: {m.File}:{m.Line}"),
            .. entries.Where(e => !mentions.Any(m => Covers(e, m.File))).Select(e => $"not needed: {e}"),
            .. mentions.Select(m => m.File).Distinct().Where(f => entries.Count(e => Covers(e, f)) > 1).Select(f => $"listed twice: {f}"),
        ];
    }

    public static List<int> Lines(Regex name, string file, string text)
    {
        var lines = (file.EndsWith(".cs", StringComparison.Ordinal) ? CSharpComments.Blank(text) : text).Split('\n');
        return [.. Enumerable.Range(0, lines.Length).Where(i => name.IsMatch(lines[i])).Select(i => i + 1)];
    }

    public static bool InScope(string relative) =>
        (relative.EndsWith(".cs", StringComparison.Ordinal) || relative.EndsWith(".json", StringComparison.Ordinal))
        && !relative.Contains("/bin/", StringComparison.Ordinal)
        && !relative.Contains("/obj/", StringComparison.Ordinal)
        && !relative.Contains("/wwwroot/", StringComparison.Ordinal);

    private static List<(string File, int Line)> Find(Regex name)
    {
        var root = RepoPaths.Root;
        return
        [
            .. Directory.EnumerateFiles(Path.Combine(root, "src"), "*", SearchOption.AllDirectories)
                .Select(file => (Full: file, Relative: Path.GetRelativePath(root, file).Replace('\\', '/')))
                .Where(f => InScope(f.Relative))
                .SelectMany(f => Lines(name, f.Relative, File.ReadAllText(f.Full)).Select(line => (f.Relative, line)))
                .Order(),
        ];
    }

    private static bool Covers(string entry, string file) =>
        entry.EndsWith('/') ? file.StartsWith(entry, StringComparison.Ordinal) : file == entry;
}

public sealed class NameMentionsTests
{
    [Theory]
    [InlineData("src/Snugshelf.Server/Http/SecurityHeaders.cs", true)]
    [InlineData("src/Snugshelf.Server/Localization/Texts/de/labels.json", true)]
    [InlineData("src/Snugshelf.Data.Sqlite/Migrations/20261120120000_Initial.cs", true)]
    [InlineData("src/Snugshelf.Server/Snugshelf.Server.csproj", false)]
    [InlineData("src/Snugshelf.Server/CLAUDE.md", false)]
    [InlineData("src/Snugshelf.Server/obj/Debug/net10.0/Generated.cs", false)]
    [InlineData("src/Snugshelf.Server/bin/Debug/net10.0/a.json", false)]
    [InlineData("src/Snugshelf.Server/wwwroot/manifest.json", false)]
    public void The_scope_is_the_code_and_json_of_src_without_build_output(string path, bool inScope) =>
        Assert.Equal(inScope, NameMentions.InScope(path));

    [Fact]
    public void A_mention_outside_the_entries_an_unneeded_entry_and_a_file_listed_twice_are_violations()
    {
        (string, int)[] mentions = [("src/A/One.cs", 3), ("src/A/Two.cs", 4), ("src/B/Three.cs", 5), ("src/Bc/Four.cs", 6)];
        var allowed = new Dictionary<string, string[]> { ["first"] = ["src/A/", "src/B/"], ["second"] = ["src/A/Two.cs", "src/C/Five.cs"] };

        Assert.Equal(
            ["not listed: src/Bc/Four.cs:6", "not needed: src/C/Five.cs", "listed twice: src/A/Two.cs"],
            NameMentions.Violations(mentions, allowed));
    }
}

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Guards of the server-localized problem texts (D173, VIEWS.md 9.3): the committed inventory of every core problem code,
/// the default texts of every owner area in its file, key shapes and wording limits, and the
/// ICU argument-name rule. Each rule also runs on hand-made input that breaks it.
/// </summary>
public sealed class ProblemTextsTests
{
    [Fact]
    public void Every_inventory_code_is_listed_once_with_its_owner_and_is_a_literal_of_its_defining_file_and_the_assemblies()
    {
        var inventory = ProblemTexts.LoadInventory();

        Assert.Empty(ProblemTexts.InventoryViolations(inventory, ProblemTexts.ServerLiterals(), ReadRepoFile));
        Assert.Contains(inventory, l => l is { Code: "request.invalid", Owner: "T1a", File: "src/Snugshelf.Server/Http/ProblemCodes.cs" });
    }

    [Fact]
    public void Every_problem_text_sits_in_its_owner_file_in_both_languages_and_meets_the_wording_limits()
    {
        Assert.Empty(ProblemTexts.TextViolations(ProblemTexts.LoadInventory(), ProblemTextFiles.FromServer()));
    }

    [Fact]
    public void No_problem_text_argument_names_an_id_exception_or_message_and_paths_stay_in_admin_keys()
    {
        Assert.Empty(ProblemTexts.ArgumentViolations(ProblemTextFiles.FromServer()));
    }

    [Fact]
    public void The_inventory_rule_finds_a_duplicate_an_unknown_owner_a_stale_file_and_a_code_without_a_literal()
    {
        ProblemInventoryLine[] inventory =
        [
            new("a.one", "T1a", "src/A.cs"),
            new("a.one", "T1a", "src/A.cs"),
            new("a.two", "T99", "src/A.cs"),
            new("a.three", "T2", "src/Gone.cs"),
            new("a.four", "T2", "src/A.cs"),
            new("Not-A-Code", "T2", "src/A.cs"),
        ];
        HashSet<string> literals = ["a.one", "a.two", "a.three", "Not-A-Code"];
        string? Read(string file) => file == "src/A.cs" ? "\"a.one\" \"a.two\" \"Not-A-Code\"" : null;

        AssertViolations(
        [
            "a.one: listed 2 times",
            "a.two: unknown owner T99",
            "a.three: defining file src/Gone.cs does not exist",
            "a.four: not a literal in its defining file src/A.cs",
            "a.four: not a string literal of any non-test assembly",
            "Not-A-Code: not a problem code",
        ], ProblemTexts.InventoryViolations(inventory, literals, Read));
    }

    [Fact]
    public void The_text_rule_checks_owner_files_key_shapes_and_wording()
    {
        ProblemInventoryLine[] inventory = [new("a.one", "T1a", "x"), new("a.two", "T1a", "x"), new("b.one", "T2", "x"), new("c.one", "T3a", "x")];
        var files = Files(
            ("de", "problems.json", new() { ["problems.a.one"] = "Eins.", ["problems.b.one"] = "B.", ["problems.a.one.Bad"] = "Variante.", ["problems.zzz.x"] = "Z." }),
            ("en", "problems.json", new() { ["problems.a.one"] = "One.", ["problems.a.two"] = "Two", ["problems.b.one"] = "B.", ["problems.a.one.Bad"] = "Variant.", ["problems.zzz.x"] = "Z." }),
            ("de", "problems.addons.json", new() { ["problems.b.one.site"] = "Seite {name}.", ["other.key"] = "Andere." }),
            ("en", "problems.addons.json", new() { ["problems.b.one.site"] = "Site {title}.", ["other.key"] = "Other." }),
            ("de", "problems.auth.json", []),
            ("en", "problems.extra.json", []),
            ("en", "common.json", new() { ["problems.a.two"] = "Misplaced." }));

        AssertViolations(
        [
            "de/problems.json: default text problems.b.one belongs to T2 (problems.addons.json)",
            "de/problems.json: problems.a.one.Bad: variant 'Bad' is not lower snake case",
            "de/problems.json: problems.zzz.x: neither a default nor a site key of an inventory code",
            "de/problems.addons.json: other.key is not a problems key",
            "en/problems.json: default text problems.b.one belongs to T2 (problems.addons.json)",
            "en/problems.json: problems.a.one.Bad: variant 'Bad' is not lower snake case",
            "en/problems.json: problems.zzz.x: neither a default nor a site key of an inventory code",
            "en/problems.addons.json: other.key is not a problems key",
            "en/problems.extra.json: not a problems file of the owner map",
            "en/common.json: problems.a.two belongs in a problems file",
            "de/problems.json: no default text problems.a.two of T1a",
            "de/problems.addons.json: no default text problems.b.one of T2",
            "en/problems.addons.json: no default text problems.b.one of T2",
            "problems.auth.json: only in de",
            "problems.a.two: not in both languages",
            "problems.b.one: German and English are the same",
            "problems.b.one.site: arguments differ (de: name; en: title)",
            "problems.zzz.x: German and English are the same",
            "T3b: problems.users.json is missing in every language",
            "T4: problems.libraries.json is missing in every language",
            "T5a: problems.items.json is missing in every language",
            "T5b: problems.discover.json is missing in every language",
            "T6: problems.social.json is missing in every language",
            "T7a: problems.playback.json is missing in every language",
            "T7b: problems.livetv.json is missing in every language",
            "T8a: problems.requests.json is missing in every language",
            "T8b: problems.feeds.json is missing in every language",
            "T9a: problems.cleanup.json is missing in every language",
            "T9b: problems.import.json is missing in every language",
        ], ProblemTexts.TextViolations(inventory, files));
    }

    [Fact]
    public void The_text_rule_refuses_a_missing_full_stop_and_an_ascii_apostrophe()
    {
        ProblemInventoryLine[] inventory = [new("a.one", "T1a", "x")];
        var files = Files(
            ("de", "problems.json", new() { ["problems.a.one"] = "Das geht nicht" }),
            ("en", "problems.json", new() { ["problems.a.one"] = "It doesn''t work." }));

        AssertViolations(["de/problems.a.one: does not end with a full stop", "en/problems.a.one: has an ASCII apostrophe"],
            ProblemTexts.TextViolations(inventory, files).Where(v => !v.EndsWith(" is missing in every language", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_argument_rule_refuses_ids_exceptions_messages_and_paths_outside_admin_keys()
    {
        var files = Files(
            ("en", "problems.json", new()
            {
                ["problems.a.one"] = "{itemId} {userIds} {ioException} {message}.",
                ["problems.a.one.folder"] = "{path} {folderPath}.",
                ["problems.a.one.admin_folder"] = "{path} {root}.",
                ["problems.a.one.title"] = "{title} {count, plural, one {# {unitPath}} other {#}}.",
            }),
            ("en", "problems.cleanup.json", new() { ["problems.b.one.folder"] = "{path}." }));

        AssertViolations(
        [
            "en/problems.a.one: argument {itemId} names an id, exception or message",
            "en/problems.a.one: argument {userIds} names an id, exception or message",
            "en/problems.a.one: argument {ioException} names an id, exception or message",
            "en/problems.a.one: argument {message} names an id, exception or message",
            "en/problems.a.one.folder: path argument {path} outside the admin keys",
            "en/problems.a.one.folder: path argument {folderPath} outside the admin keys",
            "en/problems.a.one.title: path argument {unitPath} outside the admin keys",
        ], ProblemTexts.ArgumentViolations(files));
    }

    [Fact]
    public void Argument_names_come_from_plain_arguments_and_nested_branches_but_not_from_branch_text_or_quotes()
    {
        Assert.Equal(
            ["choices", "count", "seconds", "title", "when"],
            ProblemTexts.ArgumentNames("“{title}” '{literal}' {count, plural, =0 {none} one {# {seconds, number} left} other {# of {choices}}} {when, date, short}.")
                .Order(StringComparer.Ordinal));
        Assert.Equal(["kind"], ProblemTexts.ArgumentNames("{kind, select, show {Serie} other {Film}}."));
        Assert.Throws<FormatException>(() => ProblemTexts.ArgumentNames("{open."));
    }

    private static void AssertViolations(IEnumerable<string> expected, IEnumerable<string> actual) =>
        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));

    private static string? ReadRepoFile(string file)
    {
        var path = Path.Combine(RepoPaths.Root, file);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static ProblemTextFiles Files(params (string Language, string File, Dictionary<string, string> Texts)[] files) =>
        new(files.GroupBy(f => f.Language, StringComparer.Ordinal).ToDictionary(
            g => g.Key,
            g => (IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>)g.ToDictionary(f => f.File, f => (IReadOnlyDictionary<string, string>)f.Texts, StringComparer.Ordinal),
            StringComparer.Ordinal));
}

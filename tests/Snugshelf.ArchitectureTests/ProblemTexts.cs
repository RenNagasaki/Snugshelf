using System.Collections.Frozen;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Snugshelf.Server.Localization;

namespace Snugshelf.ArchitectureTests;

/// <summary>One line of <c>ProblemCodes.inventory.txt</c> (D173): a core problem code, the task owning its default text, its defining file.</summary>
internal sealed record ProblemInventoryLine(string Code, string Owner, string File);

/// <summary>The problem texts of one language: file name -> key -> ICU pattern.</summary>
internal sealed record ProblemTextFiles(IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> Languages)
{
    /// <summary>Every <c>ServerTexts/&lt;lang&gt;/&lt;file&gt;.json</c> resource of the server assembly, per language and file.</summary>
    public static ProblemTextFiles FromServer()
    {
        var assembly = typeof(ServerTextCatalogue).Assembly;
        var languages = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("ServerTexts/", StringComparison.Ordinal)))
        {
            var parts = name["ServerTexts/".Length..].Split('/');
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var document = JsonDocument.Parse(stream);
            var texts = document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
            if (!languages.TryGetValue(parts[0], out var files))
                languages[parts[0]] = files = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
            ((Dictionary<string, IReadOnlyDictionary<string, string>>)files)[parts[1]] = texts;
        }
        return new ProblemTextFiles(languages);
    }
}

/// <summary>
/// The rules of the problem texts (D173, VIEWS.md 9.3): the committed inventory of every core problem code with its owner,
/// the owner -> text file map, key shapes, wording limits and ICU argument names. Each rule answers its violations.
/// </summary>
internal static partial class ProblemTexts
{
    public const string Prefix = "problems.";
    public const string Generic = "problems.http";
    public const string InventoryFile = "ProblemCodes.inventory.txt";

    /// <summary>The owner -> text file map of the plan (design "Text files"); every file is required.</summary>
    public static readonly FrozenDictionary<string, string> FileOfOwner = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["T1a"] = "problems.json",
        ["T2"] = "problems.addons.json",
        ["T3a"] = "problems.auth.json",
        ["T3b"] = "problems.users.json",
        ["T4"] = "problems.libraries.json",
        ["T5a"] = "problems.items.json",
        ["T5b"] = "problems.discover.json",
        ["T6"] = "problems.social.json",
        ["T7a"] = "problems.playback.json",
        ["T7b"] = "problems.livetv.json",
        ["T8a"] = "problems.requests.json",
        ["T8b"] = "problems.feeds.json",
        ["T9a"] = "problems.cleanup.json",
        ["T9b"] = "problems.import.json",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The admin-area files (T4, T9a, T9b): their keys may take server paths.</summary>
    public static readonly FrozenSet<string> AdminFiles = FrozenSet.ToFrozenSet(["problems.libraries.json", "problems.cleanup.json", "problems.import.json"], StringComparer.Ordinal);

    private static readonly string[] Languages = ["de", "en"];

    private static readonly string[] ForbiddenArgumentSuffixes = ["Id", "Ids", "Exception", "Message"];

    public static IReadOnlyList<ProblemInventoryLine> LoadInventory() =>
        ParseInventory(File.ReadAllLines(Path.Combine(RepoPaths.Root, "tests", "Snugshelf.ArchitectureTests", InventoryFile)));

    public static IReadOnlyList<ProblemInventoryLine> ParseInventory(IEnumerable<string> lines) =>
        [.. lines.Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Select(p => p.Length == 3
            ? new ProblemInventoryLine(p[0], p[1], p[2])
            : throw new InvalidOperationException($"Inventory line '{string.Join('\t', p)}' is not code, owner, file."))];

    /// <summary>Codes listed twice, malformed codes, unknown owners, defining files without the code literal, codes no assembly has as a literal.</summary>
    public static List<string> InventoryViolations(IReadOnlyList<ProblemInventoryLine> inventory, IReadOnlySet<string> literals, Func<string, string?> readFile)
    {
        var violations = new List<string>();
        violations.AddRange(inventory.GroupBy(l => l.Code, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"{g.Key}: listed {g.Count()} times"));
        foreach (var line in inventory)
        {
            if (!CodeShape().IsMatch(line.Code))
                violations.Add($"{line.Code}: not a problem code");
            if (!FileOfOwner.ContainsKey(line.Owner))
                violations.Add($"{line.Code}: unknown owner {line.Owner}");
            if (readFile(line.File) is not { } source)
                violations.Add($"{line.Code}: defining file {line.File} does not exist");
            else if (!source.Contains('"' + line.Code + '"', StringComparison.Ordinal))
                violations.Add($"{line.Code}: not a literal in its defining file {line.File}");
            if (!literals.Contains(line.Code))
                violations.Add($"{line.Code}: not a string literal of any non-test assembly");
        }
        return violations;
    }

    /// <summary>
    /// Per owner: its file exists and every code it owns has its default text there in both languages. Every problems key
    /// sits in a mapped problems file, a default only in its owner's file, a site key names an inventory code and a lower
    /// snake case variant; German and English differ, end with a full stop, use no ASCII apostrophe and the same arguments.
    /// </summary>
    public static List<string> TextViolations(IReadOnlyList<ProblemInventoryLine> inventory, ProblemTextFiles files)
    {
        var violations = new List<string>();
        var ownerOfCode = inventory.GroupBy(l => l.Code, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Owner, StringComparer.Ordinal);
        var mappedFiles = FileOfOwner.Values.ToHashSet(StringComparer.Ordinal);
        foreach (var language in Languages)
        {
            foreach (var (file, texts) in Files(files, language))
            {
                var isProblemFile = file.StartsWith("problems", StringComparison.Ordinal);
                if (isProblemFile && !mappedFiles.Contains(file))
                    violations.Add($"{language}/{file}: not a problems file of the owner map");
                foreach (var key in texts.Keys)
                {
                    if (!key.StartsWith(Prefix, StringComparison.Ordinal))
                    {
                        if (isProblemFile)
                            violations.Add($"{language}/{file}: {key} is not a problems key");
                        continue;
                    }
                    if (!isProblemFile)
                    {
                        violations.Add($"{language}/{file}: {key} belongs in a problems file");
                        continue;
                    }
                    if (KeyViolation(key, file, ownerOfCode) is { } violation)
                        violations.Add($"{language}/{file}: {violation}");
                }
            }
        }

        foreach (var (owner, file) in FileOfOwner)
        {
            var present = Languages.Where(l => Files(files, l).ContainsKey(file)).ToList();
            if (present.Count == 0)
            {
                violations.Add($"{owner}: {file} is missing in every language");
                continue;
            }
            if (present.Count == 1)
            {
                violations.Add($"{file}: only in {present[0]}");
                continue;
            }
            foreach (var line in inventory.Where(l => l.Owner == owner))
            {
                foreach (var language in Languages.Where(l => !Files(files, l)[file].ContainsKey(Prefix + line.Code)))
                    violations.Add($"{language}/{file}: no default text {Prefix}{line.Code} of {owner}");
            }
        }

        foreach (var (key, patterns) in ProblemKeys(files))
        {
            if (!patterns.TryGetValue("de", out var german) || !patterns.TryGetValue("en", out var english))
            {
                violations.Add($"{key}: not in both languages");
                continue;
            }
            if (german == english)
                violations.Add($"{key}: German and English are the same");
            foreach (var (language, pattern) in patterns)
            {
                if (!pattern.TrimEnd().EndsWith('.'))
                    violations.Add($"{language}/{key}: does not end with a full stop");
                if (pattern.Contains('\'', StringComparison.Ordinal))
                    violations.Add($"{language}/{key}: has an ASCII apostrophe");
            }
            var germanArguments = ArgumentNames(german).Order(StringComparer.Ordinal).ToList();
            var englishArguments = ArgumentNames(english).Order(StringComparer.Ordinal).ToList();
            if (!germanArguments.SequenceEqual(englishArguments, StringComparer.Ordinal))
                violations.Add($"{key}: arguments differ (de: {string.Join(", ", germanArguments)}; en: {string.Join(", ", englishArguments)})");
        }
        return violations;
    }

    /// <summary>Argument names never end in Id, Ids, Exception or Message; path-style arguments only in admin keys.</summary>
    public static List<string> ArgumentViolations(ProblemTextFiles files)
    {
        var violations = new List<string>();
        foreach (var language in Languages)
        {
            foreach (var (file, texts) in Files(files, language).Where(f => f.Key.StartsWith("problems", StringComparison.Ordinal)))
            {
                foreach (var (key, pattern) in texts)
                {
                    foreach (var name in ArgumentNames(pattern))
                    {
                        if (ForbiddenArgumentSuffixes.Any(s => name.EndsWith(s, StringComparison.Ordinal) || name.Equals(s, StringComparison.OrdinalIgnoreCase)))
                            violations.Add($"{language}/{key}: argument {{{name}}} names an id, exception or message");
                        if (IsPathArgument(name) && !IsAdminKey(key, file))
                            violations.Add($"{language}/{key}: path argument {{{name}}} outside the admin keys");
                    }
                }
            }
        }
        return violations;
    }

    /// <summary>The site key variant starts with <c>admin_</c>, or the key is in an admin-area file.</summary>
    public static bool IsAdminKey(string key, string file) =>
        AdminFiles.Contains(file) || key[(key.LastIndexOf('.') + 1)..].StartsWith("admin_", StringComparison.Ordinal);

    private static bool IsPathArgument(string name) =>
        name.Equals("path", StringComparison.OrdinalIgnoreCase) || name.Equals("paths", StringComparison.OrdinalIgnoreCase)
        || name.Equals("root", StringComparison.OrdinalIgnoreCase) || name.EndsWith("Path", StringComparison.Ordinal)
        || name.EndsWith("Paths", StringComparison.Ordinal) || name.EndsWith("Root", StringComparison.Ordinal);

    private static string? KeyViolation(string key, string file, IReadOnlyDictionary<string, string> ownerOfCode)
    {
        if (key == Generic)
            return file == FileOfOwner["T1a"] ? null : $"{key} belongs in {FileOfOwner["T1a"]}";
        var rest = key[Prefix.Length..];
        if (ownerOfCode.TryGetValue(rest, out var owner))
            return FileOfOwner.GetValueOrDefault(owner) == file ? null : $"default text {key} belongs to {owner} ({FileOfOwner.GetValueOrDefault(owner)})";
        var code = ownerOfCode.Keys.Where(c => rest.StartsWith(c + ".", StringComparison.Ordinal)).MaxBy(c => c.Length);
        if (code is null)
            return $"{key}: neither a default nor a site key of an inventory code";
        var variant = rest[(code.Length + 1)..];
        return VariantShape().IsMatch(variant) ? null : $"{key}: variant '{variant}' is not lower snake case";
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Files(ProblemTextFiles files, string language) =>
        files.Languages.TryGetValue(language, out var byFile) ? byFile : new Dictionary<string, IReadOnlyDictionary<string, string>>();

    private static Dictionary<string, Dictionary<string, string>> ProblemKeys(ProblemTextFiles files)
    {
        var keys = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (language, byFile) in files.Languages)
        {
            foreach (var (key, pattern) in byFile.Where(f => f.Key.StartsWith("problems", StringComparison.Ordinal)).SelectMany(f => f.Value)
                .Where(t => t.Key.StartsWith(Prefix, StringComparison.Ordinal)))
            {
                if (!keys.TryGetValue(key, out var patterns))
                    keys[key] = patterns = new Dictionary<string, string>(StringComparer.Ordinal);
                patterns[language] = pattern;
            }
        }
        return keys;
    }

    /// <summary>The ICU MessageFormat argument names of <paramref name="pattern"/>, those inside plural and select branches included.</summary>
    public static IReadOnlySet<string> ArgumentNames(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        Text(pattern, ref i, names, nested: false);
        return names;
    }

    private static void Text(string p, ref int i, HashSet<string> names, bool nested)
    {
        while (i < p.Length)
        {
            switch (p[i])
            {
                case '\'' when i + 1 < p.Length && p[i + 1] == '\'':
                    i += 2;
                    break;
                case '\'' when i + 1 < p.Length && p[i + 1] is '{' or '}' or '#':
                    var end = p.IndexOf('\'', i + 1);
                    i = end < 0 ? p.Length : end + 1;
                    break;
                case '{':
                    i++;
                    Argument(p, ref i, names);
                    break;
                case '}' when nested:
                    return;
                case '}':
                    throw new FormatException($"Unbalanced '}}' in '{p}'.");
                default:
                    i++;
                    break;
            }
        }
        if (nested)
            throw new FormatException($"Unclosed branch in '{p}'.");
    }

    private static void Argument(string p, ref int i, HashSet<string> names)
    {
        names.Add(Token(p, ref i));
        if (Next(p, ref i) == '}')
        {
            i++;
            return;
        }
        Expect(p, ref i, ',');
        var type = Token(p, ref i);
        if (Next(p, ref i) == '}')
        {
            i++;
            return;
        }
        Expect(p, ref i, ',');
        if (type is "plural" or "select" or "selectordinal")
        {
            while (Next(p, ref i) != '}')
            {
                if (Token(p, ref i).StartsWith("offset:", StringComparison.Ordinal))
                    continue;
                Expect(p, ref i, '{');
                Text(p, ref i, names, nested: true);
                i++;
            }
            i++;
            return;
        }
        for (var depth = 1; depth > 0; i++)
        {
            if (i >= p.Length)
                throw new FormatException($"Unclosed argument in '{p}'.");
            depth += p[i] switch { '{' => 1, '}' => -1, _ => 0 };
        }
    }

    private static string Token(string p, ref int i)
    {
        Next(p, ref i);
        var start = i;
        while (i < p.Length && !char.IsWhiteSpace(p[i]) && p[i] is not (',' or '{' or '}'))
            i++;
        return i > start ? p[start..i] : throw new FormatException($"Missing name at {start} in '{p}'.");
    }

    private static char Next(string p, ref int i)
    {
        while (i < p.Length && char.IsWhiteSpace(p[i]))
            i++;
        return i < p.Length ? p[i] : throw new FormatException($"Unexpected end of '{p}'.");
    }

    private static void Expect(string p, ref int i, char expected)
    {
        if (Next(p, ref i) != expected)
            throw new FormatException($"Expected '{expected}' at {i} in '{p}'.");
        i++;
    }

    /// <summary>Every <c>ldstr</c> operand in the non-test Snugshelf assemblies of <paramref name="directory"/> (fixture addons and test projects left out).</summary>
    public static HashSet<string> StringLiterals(string directory)
    {
        var literals = new HashSet<string>(StringComparer.Ordinal);
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(directory);
        foreach (var path in Directory.EnumerateFiles(directory, "Snugshelf.*.dll")
            .Where(p => !Path.GetFileName(p).Contains("Tests", StringComparison.Ordinal) && !Path.GetFileName(p).Contains(".Fixtures.", StringComparison.Ordinal)))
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

    public static HashSet<string> ServerLiterals() => StringLiterals(Path.GetDirectoryName(typeof(ServerTextCatalogue).Assembly.Location)!);

    [GeneratedRegex(@"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex CodeShape();

    [GeneratedRegex(@"^[a-z][a-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex VariantShape();
}

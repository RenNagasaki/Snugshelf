using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json;

namespace Snugshelf.Server.Localization;

/// <summary>
/// The server texts per language: every embedded <c>Localization/Texts/&lt;lang&gt;/*.json</c> (one file per area, a flat
/// object of key to ICU MessageFormat string) merged into one table per language. A key in two files of one language
/// throws, so areas never overwrite each other silently.
/// </summary>
public sealed class ServerTextCatalogue
{
    internal const string ResourcePrefix = "ServerTexts/";

    private ServerTextCatalogue(FrozenDictionary<string, FrozenDictionary<string, string>> texts) => Texts = texts;

    /// <summary>Language -> key -> pattern.</summary>
    public FrozenDictionary<string, FrozenDictionary<string, string>> Texts { get; }

    public static ServerTextCatalogue FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var files = new List<ServerTextFile>();
        foreach (var name in assembly.GetManifestResourceNames())
        {
            var path = name.Replace('\\', '/');
            if (!path.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !path.EndsWith(".json", StringComparison.Ordinal))
                continue;
            var parts = path[ResourcePrefix.Length..].Split('/');
            if (parts.Length != 2)
                throw new InvalidOperationException($"Server text resource '{name}' is not Texts/<lang>/<area>.json.");
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            files.Add(new ServerTextFile(parts[0], parts[1], reader.ReadToEnd()));
        }
        return From(files);
    }

    public static ServerTextCatalogue From(IEnumerable<ServerTextFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var languages = new Dictionary<string, Dictionary<string, (string Pattern, string File)>>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (!languages.TryGetValue(file.Language, out var texts))
                languages[file.Language] = texts = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            foreach (var (key, pattern) in Parse(file))
            {
                if (texts.TryGetValue(key, out var existing))
                    throw new InvalidOperationException(
                        $"Server text key '{key}' of language '{file.Language}' is in both {existing.File} and {file.Name}.");
                texts[key] = (pattern, file.Name);
            }
        }
        return new ServerTextCatalogue(languages.ToFrozenDictionary(
            l => l.Key,
            l => l.Value.ToFrozenDictionary(t => t.Key, t => t.Value.Pattern, StringComparer.Ordinal),
            StringComparer.Ordinal));
    }

    private static IEnumerable<KeyValuePair<string, string>> Parse(ServerTextFile file)
    {
        using var document = JsonDocument.Parse(file.Json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Server text file {file.Language}/{file.Name} is not a JSON object.");
        var result = new List<KeyValuePair<string, string>>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException($"Server text '{property.Name}' in {file.Language}/{file.Name} is not a string.");
            if (!seen.Add(property.Name))
                throw new InvalidOperationException($"Server text key '{property.Name}' appears twice in {file.Language}/{file.Name}.");
            result.Add(new(property.Name, property.Value.GetString()!));
        }
        return result;
    }
}

/// <summary>One text file: language folder, file name and its JSON.</summary>
public sealed record ServerTextFile(string Language, string Name, string Json);

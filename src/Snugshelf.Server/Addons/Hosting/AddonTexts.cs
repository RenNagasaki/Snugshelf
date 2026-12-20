using System.Collections;
using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jeffijoe.MessageFormat;
using Snugshelf.Addons.Abstractions.Texts;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>A translations file that is not a flat object of valid ICU strings; refuses the addon with <see cref="Exception.Message"/>.</summary>
public sealed class AddonTextsException(string message) : Exception(message);

/// <summary>
/// The addon's <see cref="IAddonTexts"/> (contract 1.3.0, ADDONS.md 5.5): every <c>translations/&lt;lang&gt;.json</c> of the
/// addon folder, read and checked at load. A file name must be a lowercase language tag, the content a flat JSON object
/// of strings, each string an ICU MessageFormat pattern that formats; anything else throws <see cref="AddonTextsException"/>.
/// Lookup: the language, its primary subtag, <see cref="Fallback"/>, the key.
/// </summary>
public sealed partial class AddonTexts : IAddonTexts
{
    public const string FolderName = "translations";

    public const string Fallback = "en";

    private static readonly IReadOnlyDictionary<string, object?> NoArguments = new Dictionary<string, object?>();

    private readonly FrozenDictionary<string, FrozenDictionary<string, string>> _texts;
    private readonly FrozenDictionary<string, MessageFormatter> _formatters;

    private AddonTexts(FrozenDictionary<string, FrozenDictionary<string, string>> texts)
    {
        _texts = texts;
        _formatters = texts.Keys.ToFrozenDictionary(l => l, l => new MessageFormatter(useCache: true, culture: CultureOf(l)), StringComparer.Ordinal);
        Languages = [.. texts.Keys.Order(StringComparer.Ordinal)];
    }

    public static AddonTexts Empty { get; } = new(FrozenDictionary<string, FrozenDictionary<string, string>>.Empty);

    [GeneratedRegex("^[a-z]{2,3}(-[a-z0-9]{2,8})*$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguagePattern();

    public IReadOnlyList<string> Languages { get; }

    /// <summary>Reads <c>translations/*.json</c> of <paramref name="addonFolder"/>; no folder gives <see cref="Empty"/>.</summary>
    public static AddonTexts Load(string addonFolder)
    {
        ArgumentNullException.ThrowIfNull(addonFolder);
        var folder = Path.Combine(addonFolder, FolderName);
        if (!Directory.Exists(folder))
            return Empty;
        var files = new List<(string Language, string Json)>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
        {
            string json;
            try
            {
                json = File.ReadAllText(path);
            }
            catch (IOException e)
            {
                throw new AddonTextsException($"{FolderName}/{Path.GetFileName(path)} cannot be read: {e.Message}");
            }
            files.Add((Path.GetFileNameWithoutExtension(path), json));
        }
        return From(files);
    }

    /// <summary>The texts of <paramref name="files"/> (language, JSON); throws <see cref="AddonTextsException"/> for an invalid one.</summary>
    public static AddonTexts From(IEnumerable<(string Language, string Json)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var texts = new Dictionary<string, FrozenDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (language, json) in files)
        {
            var name = $"{FolderName}/{language}.json";
            if (!LanguagePattern().IsMatch(language))
                throw new AddonTextsException($"{name}: the file name is no lowercase language tag ({LanguagePattern()}).");
            texts[language] = Parse(name, language, json);
        }
        return new AddonTexts(texts.ToFrozenDictionary(StringComparer.Ordinal));
    }

    public bool Contains(string language, string key) =>
        language is not null && key is not null && _texts.TryGetValue(language, out var texts) && texts.ContainsKey(key);

    public string Format(string language, string key, IReadOnlyDictionary<string, object?>? arguments = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        foreach (var candidate in Candidates(language))
        {
            if (_texts.TryGetValue(candidate, out var texts) && texts.TryGetValue(key, out var pattern))
                return _formatters[candidate].FormatMessage(pattern, arguments ?? NoArguments);
        }
        return key;
    }

    private static IEnumerable<string> Candidates(string? language)
    {
        if (!string.IsNullOrEmpty(language))
        {
            var lower = language.ToLowerInvariant();
            yield return lower;
            var dash = lower.IndexOf('-', StringComparison.Ordinal);
            if (dash > 0)
                yield return lower[..dash];
        }
        yield return Fallback;
    }

    private static FrozenDictionary<string, string> Parse(string name, string language, string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException e)
        {
            throw new AddonTextsException($"{name} is not valid JSON: {e.Message}");
        }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new AddonTextsException($"{name} is not a JSON object.");
            var formatter = new MessageFormatter(useCache: false, culture: CultureOf(language));
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                    throw new AddonTextsException($"{name}: '{property.Name}' is not a string.");
                if (!result.TryAdd(property.Name, property.Value.GetString()!))
                    throw new AddonTextsException($"{name}: '{property.Name}' appears twice.");
                CheckPattern(name, property.Name, result[property.Name], formatter);
            }
            return result.ToFrozenDictionary(StringComparer.Ordinal);
        }
    }

    // Parsing alone misses unknown formatters and broken plural blocks; formatting with any argument finds them.
    private static void CheckPattern(string name, string key, string pattern, MessageFormatter formatter)
    {
        try
        {
            foreach (var value in new object[] { 1, 2 })
                formatter.FormatMessage(pattern, new AnyArgument(value));
        }
#pragma warning disable CA1031 // Any failure of the library on an addon's pattern refuses the addon with the reason.
        catch (Exception e)
#pragma warning restore CA1031
        {
            throw new AddonTextsException($"{name}: '{key}' is no valid ICU message ({e.GetType().Name}: {e.Message}).");
        }
    }

    private static CultureInfo CultureOf(string language)
    {
        try
        {
            return CultureInfo.GetCultureInfo(language, predefinedOnly: true);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    private sealed class AnyArgument(object value) : IReadOnlyDictionary<string, object?>
    {
        public object? this[string key] => value;

        public IEnumerable<string> Keys => [];

        public IEnumerable<object?> Values => [];

        public int Count => 0;

        public bool ContainsKey(string key) => true;

        public bool TryGetValue(string key, out object? result)
        {
            result = value;
            return true;
        }

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => Enumerable.Empty<KeyValuePair<string, object?>>().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

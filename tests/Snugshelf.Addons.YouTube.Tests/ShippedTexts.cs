using System.Text.Json;
using Snugshelf.Addons.Abstractions.Texts;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>The shipped translation files with plain argument replacement, which is all their messages use.</summary>
internal sealed class ShippedTexts : IAddonTexts
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "translations");

    public IReadOnlyList<string> Languages { get; } = [.. Directory.GetFiles(Folder).Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal)];

    public static Dictionary<string, string> Read(string language) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Folder, language + ".json")))!;

    public bool Contains(string language, string key) => Read(language).ContainsKey(key);

    public string Format(string language, string key, IReadOnlyDictionary<string, object?>? arguments = null)
    {
        var text = Read(language)[key];
        foreach (var (name, value) in arguments ?? new Dictionary<string, object?>())
            text = text.Replace("{" + name + "}", $"{value}", StringComparison.Ordinal);
        return text;
    }
}

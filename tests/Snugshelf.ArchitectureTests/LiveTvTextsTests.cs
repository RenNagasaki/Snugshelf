using System.Text.Json;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Every Live TV code (<see cref="LiveTvErrors.All"/>) has a text in every language of the WebUI under
/// <c>errors.&lt;code&gt;</c> in <c>web/src/i18n/locales/&lt;language&gt;/livetv.json</c>, and the file holds only these codes.
/// </summary>
public sealed class LiveTvTextsTests
{
    public static TheoryData<string> Languages() => ["de", "en"];

    private static JsonElement Errors(string language)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Root, "web", "src", "i18n", "locales", language, "livetv.json")));
        return document.RootElement.GetProperty("errors").Clone();
    }

    private static bool Has(JsonElement errors, string code)
    {
        var node = errors;
        foreach (var part in code.Split('.'))
        {
            if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(part, out node))
                return false;
        }
        return node.ValueKind == JsonValueKind.String && node.GetString()!.Length > 0;
    }

    private static int Count(JsonElement node) =>
        node.ValueKind == JsonValueKind.Object ? node.EnumerateObject().Sum(p => Count(p.Value)) : 1;

    [Theory]
    [MemberData(nameof(Languages))]
    public void Codes_have_texts(string language)
    {
        var errors = Errors(language);

        Assert.All(LiveTvErrors.All, code => Assert.True(Has(errors, code), $"{language}: {code}"));
        Assert.Equal(LiveTvErrors.All.Count, Count(errors));
    }
}

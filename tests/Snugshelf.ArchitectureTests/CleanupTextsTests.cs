using System.Text.Json;
using Snugshelf.Core.Cleanup;
using Snugshelf.Data.Cleanup;
using Snugshelf.Integrations.Arr;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Jeder Code der Lösch-Regeln (<see cref="CleanupErrors.All"/> samt <c>cleanup.trash_left</c>) hat einen Text in jeder
/// Sprache der WebUI unter <c>errors.&lt;code&gt;</c> in <c>web/src/i18n/locales/&lt;sprache&gt;/cleanup.json</c> (M4 Welle 0b-2),
/// dazu <c>item.protected</c> in <c>metadata.json</c> und die *arr-Codes der Lösch-Regeln in <c>libraries.json</c>.
/// Die Datei enthält nur diese Codes (kein toter Text).
/// </summary>
public sealed class CleanupTextsTests
{
    public static TheoryData<string> Languages() => ["de", "en"];

    private static JsonElement Errors(string language, string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Root, "web", "src", "i18n", "locales", language, file)));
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
        return node.ValueKind == JsonValueKind.String;
    }

    private static int Count(JsonElement node) =>
        node.ValueKind == JsonValueKind.Object ? node.EnumerateObject().Sum(p => Count(p.Value)) : 1;

    [Theory]
    [MemberData(nameof(Languages))]
    public void Codes_have_texts(string language)
    {
        var cleanup = Errors(language, "cleanup.json");
        var codes = CleanupErrors.All.Append(CleanupDataErrors.TrashLeft).Distinct().ToList();

        Assert.All(codes, code => Assert.True(Has(cleanup, code), $"{language}: {code}"));
        Assert.Equal(codes.Count, Count(cleanup));
        Assert.True(Has(Errors(language, "metadata.json"), CleanupDataErrors.ItemProtected), $"{language}: {CleanupDataErrors.ItemProtected}");
        var libraries = Errors(language, "libraries.json");
        Assert.All(new[] { ArrErrors.UnmonitorPending, ArrErrors.EntryNotFound, "library.busy" },
            code => Assert.True(Has(libraries, code), $"{language}: {code}"));
    }
}

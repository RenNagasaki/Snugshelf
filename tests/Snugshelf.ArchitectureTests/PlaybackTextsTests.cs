using System.Text.Json;
using Snugshelf.Core.Playback;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Jeder Fehlercode <c>playback.*</c>, jeder Hinweis-Code (<see cref="PlaybackNotices"/>, Welle 0b) und jede Begründung (<see cref="PlaybackReasons"/>) hat einen Text in jeder Sprache
/// der WebUI (D81, N-1, B-7): <c>web/src/i18n/locales/&lt;sprache&gt;/player.json</c>.
/// </summary>
public sealed class PlaybackTextsTests
{
    public static TheoryData<string> Languages() => ["de", "en"];

    [Theory]
    [MemberData(nameof(Languages))]
    public void Codes_and_reasons_have_texts(string language)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Root, "web", "src", "i18n", "locales", language, "player.json")));
        var errors = document.RootElement.GetProperty("errors").GetProperty("playback");
        var reasons = document.RootElement.GetProperty("playback").GetProperty("reasons");

        var codes = PlaybackErrors.All.Concat(PlaybackNotices.All).ToList();
        Assert.All(codes, code => Assert.True(errors.TryGetProperty(code["playback.".Length..], out _), $"{language}: {code}"));
        Assert.All(PlaybackReasons.All, reason => Assert.True(reasons.TryGetProperty(reason, out _), $"{language}: {reason}"));
        Assert.Equal(codes.Count, errors.EnumerateObject().Count());
        Assert.Equal(PlaybackReasons.All.Count, reasons.EnumerateObject().Count());
    }
}

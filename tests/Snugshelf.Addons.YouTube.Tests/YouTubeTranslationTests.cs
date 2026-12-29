using System.Reflection;

namespace Snugshelf.Addons.YouTube.Tests;

public sealed class YouTubeTranslationTests
{
    /// <summary>Texts the host reads by its own rule, so no constant names them.</summary>
    private static readonly string[] HostTexts = ["libraryTypes.youtube", "notificationKinds.video"];

    [Fact]
    public void Both_languages_ship_exactly_the_texts_the_addon_and_the_host_use()
    {
        var used = typeof(YouTubeTexts).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetRawConstantValue()!)
            .Concat(HostTexts).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(["de", "en"], new ShippedTexts().Languages);
        Assert.Equal(used, ShippedTexts.Read("en").Keys.Order(StringComparer.Ordinal));
        Assert.Equal(used, ShippedTexts.Read("de").Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("en", "YouTube", "New YouTube videos", "New video from Workshop: A shelf", "Linked with Workshop.")]
    [InlineData("de", "YouTube", "Neue YouTube-Videos", "Neues Video von Workshop: A shelf", "Verkn\u00fcpft mit Workshop.")]
    public void The_labels_and_the_texts_with_arguments_keep_their_wording(string language, string type, string kind, string line, string account)
    {
        var texts = new ShippedTexts();
        var arguments = new Dictionary<string, object?> { ["channel"] = "Workshop", ["title"] = "A shelf" };

        Assert.Equal((type, kind, line, account), (texts.Format(language, "libraryTypes.youtube"), texts.Format(language, "notificationKinds.video"),
            texts.Format(language, YouTubeTexts.NotificationVideo, arguments), texts.Format(language, YouTubeTexts.AccountActive, arguments)));
    }
}

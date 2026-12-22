using Snugshelf.Core.Notifications;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Tests.Localization;

/// <summary>Labels and lines of notification kinds (D168): core kinds from the server texts, addon kinds from their source.</summary>
public sealed class NotificationTextsTests : IAsyncDisposable
{
    private readonly AddonRegistry _addons = new();

    private readonly NotificationTexts _texts;

    public NotificationTextsTests() =>
        _texts = new NotificationTexts(new ServerTexts(ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly), fallBackToEnglish: false), _addons);

    private static Dictionary<string, string> Details(params (string Key, string Value)[] values) =>
        values.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);

    [Fact]
    public void Core_kinds_have_their_label_per_language()
    {
        Assert.Equal("Erfüllte Anfragen", _texts.Label(NotificationKinds.RequestAvailable, "de"));
        Assert.Equal("Fulfilled requests", _texts.Label(NotificationKinds.RequestAvailable, "en"));
        Assert.Equal("New YouTube videos", _texts.Label(NotificationKinds.YouTubeVideo, "en"));
        Assert.Equal("Neue Feed-Einträge", _texts.Label(NotificationKinds.FeedEntry, "de"));
        Assert.Equal("New feed entries", _texts.Label(NotificationKinds.FeedEntry, "en"));
    }

    [Fact]
    public void A_kind_of_no_loaded_addon_is_labelled_with_itself() =>
        Assert.Equal("org.example.gone:new-thing", _texts.Label("org.example.gone:new-thing", "de"));

    [Fact]
    public void The_line_of_a_core_kind_follows_its_details()
    {
        Assert.Equal("Heat steht jetzt im Regal.", _texts.Line(NotificationKinds.RequestAvailable, "Heat", Details(("quality", "standard")), null, "de"));
        Assert.Equal("Heat is on the shelf in 4K now.", _texts.Line(NotificationKinds.RequestAvailable, "Heat", Details(("quality", "4k")), null, "en"));
        Assert.Equal("A title is on the shelf now.", _texts.Line(NotificationKinds.RequestAvailable, null, Details(), null, "en"));
    }

    [Fact]
    public void A_feed_entry_line_names_its_source_and_falls_back_to_the_title_without_one()
    {
        Assert.Equal("Neu in Morgenpodcast: Folge 12", _texts.Line(NotificationKinds.FeedEntry, "Folge 12", Details(("sourceTitle", "Morgenpodcast")), null, "de"));
        Assert.Equal("New in Morning cast: Episode 12", _texts.Line(NotificationKinds.FeedEntry, "Episode 12", Details(("sourceTitle", "Morning cast")), null, "en"));
        Assert.Equal("Episode 12", _texts.Line(NotificationKinds.FeedEntry, "Episode 12", Details(), null, "en"));
    }

    [Fact]
    public void The_source_line_wins_and_a_kind_without_one_shows_its_title()
    {
        Assert.Equal("New book on your shelf: Dune", _texts.Line("org.example.books:new-book", "Dune", Details(), "New book on your shelf: Dune", "en"));
        Assert.Equal("Dune", _texts.Line("org.example.books:new-book", "Dune", Details(), null, "en"));
        Assert.Equal("Ein Titel", _texts.Line("org.example.books:new-book", null, Details(), "  ", "de"));
    }

    public ValueTask DisposeAsync() => _addons.DisposeAsync();
}

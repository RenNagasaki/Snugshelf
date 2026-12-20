using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Abstractions.Tests.ViewContributions;

/// <summary>The request helpers and value rules of view contributions and notification drafts (contract 1.3.0).</summary>
public sealed class ViewContributionTests
{
    private static readonly Guid ItemId = Guid.Parse("0193a000-0000-7000-8000-000000000001");

    private static AddonViewRequest Request(string route = "item/x") => new()
    {
        Viewer = new AddonViewer(Guid.Empty, false),
        AdminView = false,
        Language = "de",
        Format = 1,
        Route = route,
        Values = new Dictionary<string, string> { ["id"] = ItemId.ToString("D"), ["slug"] = "not-a-guid" },
        Query = new Dictionary<string, IReadOnlyList<string>> { ["sort"] = ["title"], ["tag"] = ["a", "b"] },
    };

    [Fact]
    public void A_document_of_the_request_carries_its_format_route_and_language()
    {
        var document = Request("addon/org.example.books/stats?seed=1").Document("Stats", ViewKind.Page, []);

        Assert.Equal((1, "addon/org.example.books/stats?seed=1", "de", "Stats", (string?)null),
            (document.Format, document.Route, document.Lang, document.Title, document.Redirect));
    }

    [Fact]
    public void Id_reads_a_guid_value_and_query_value_a_single_one()
    {
        var request = Request();

        Assert.Equal((ItemId, (Guid?)null, (Guid?)null), (request.Id(), request.Id("slug"), request.Id("missing")));
        Assert.Equal(("title", (string?)null, (string?)null), (request.QueryValue("sort"), request.QueryValue("tag"), request.QueryValue("missing")));
    }

    [Fact]
    public void A_navigation_route_is_relative_and_the_badge_not_negative()
    {
        Assert.Throws<ArgumentException>(() => new AddonNavigationEntry("Stats", "/stats"));
        Assert.Throws<ArgumentException>(() => new AddonNavigationEntry("Stats", "stats/"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AddonNavigationEntry("Stats", "stats", badge: -1));
    }

    [Theory]
    [InlineData("item.after-header", true)]
    [InlineData("item.after-actions", true)]
    [InlineData("item.after-children", true)]
    [InlineData("item.end", true)]
    [InlineData("search.results", true)]
    [InlineData("home", false)]
    [InlineData("item/after-header", false)]
    public void Only_the_five_slots_are_known(string slot, bool known) => Assert.Equal(known, ViewSlots.IsKnown(slot));

    [Fact]
    public void A_notification_draft_takes_a_local_kind_and_a_catalogue_id_with_provider()
    {
        var draft = new AddonNotificationDraft(Guid.Empty, "new-book", "book-1",
            targetCatalogue: new AddonCatalogueTarget(KindContent.Series, "tmdb:12345"));

        Assert.Equal(("new-book", "tmdb:12345", KindContent.Series), (draft.Kind, draft.TargetCatalogue!.CatalogueId, draft.TargetCatalogue.Content));
        Assert.Throws<ArgumentException>(() => new AddonNotificationDraft(Guid.Empty, "org.example.books:new-book", "k"));
        Assert.Throws<ArgumentException>(() => new AddonNotificationDraft(Guid.Empty, "new-book", ""));
        Assert.Throws<ArgumentException>(() => new AddonCatalogueTarget(KindContent.Movie, "12345"));
        Assert.Throws<ArgumentException>(() => new AddonCatalogueTarget(KindContent.Movie, "tmdb:"));
    }
}

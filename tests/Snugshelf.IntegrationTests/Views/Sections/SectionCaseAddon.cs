using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.IntegrationTests.Addons;

namespace Snugshelf.IntegrationTests.Views.Sections;

/// <summary>
/// A small addon on contract 1.7.0: the library type <c>tapes</c> with the listed kind <c>tape</c> (audio player), its item
/// view over the host's item sections and one slot section. The route query <c>case</c> picks what the view returns.
/// </summary>
public sealed class SectionCaseAddon : IAddon
{
    public const string Type = "tapes";
    public const string Kind = "tape";
    public const string SlotName = "again";

    public void Configure(IAddonBuilder builder)
    {
        builder.AddLibraryType<TapesType>(Type);
        builder.AddItemView<TapeView>(Kind);
        builder.AddSlotSection<TapeSlot>(ViewSlots.ItemEnd, SlotName);
    }
}

public sealed class TapesType : TestLibraryType
{
    public override string Name => SectionCaseAddon.Type;

    public override IReadOnlyList<KindDescriptor> Kinds { get; } =
        [new(SectionCaseAddon.Kind, KindRole.Standalone, KindFlags.Listed, KindContent.Movie, Engines.AudioPlayer)];
}

public sealed class TapeView(IItemSections items) : IViewContributor
{
    private static readonly ItemActionOptions Everything =
        new() { Play = true, Trailer = true, Favorite = true, Watchlist = true, Recommend = true, Review = true };

    public async Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, string> { ["id"] = request.QueryValue("other") ?? string.Empty };
        var opened = request.QueryValue("case") == "foreign" ? request with { Values = values } : request;
        if (await items.OpenAsync(opened, cancellationToken) is not { } page)
            return request.Document("refused", ViewKind.Page, []);
        var gallery = page.GalleryAsync(new ItemSectionOptions { Id = "pictures", Title = "Covers" }, cancellationToken);
        var similar = page.SimilarAsync(null, cancellationToken);
        var header = await page.HeaderAsync(new ItemHeaderOptions { Subtitle = "Side A", Caption = "Track 1" }, cancellationToken);
        var below = Guid.TryParse(request.QueryValue("other"), out var parent)
            ? await page.ChildrenAsync(new ItemChildrenOptions { ParentId = parent, SectionId = "children", Title = "Below" }, cancellationToken)
            : null;
        var reviews = await page.ReviewsAsync("Voices", cancellationToken);
        var actions = await page.ActionsAsync(Everything, cancellationToken);
        if (request.QueryValue("case") == "copy")
            actions = actions with { Title = "Mine" };
        return await page.DocumentAsync([header, actions, below, await gallery, .. reviews, await similar], cancellationToken);
    }
}

public sealed class TapeSlot(IItemSections items) : IViewContributor
{
    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken) => Task.FromResult<ViewDocument?>(null);

    public async Task<ViewSection?> BuildSectionAsync(AddonViewRequest request, string sectionId, CancellationToken cancellationToken) =>
        request.QueryValue("case") == "slot" && await items.OpenAsync(request, cancellationToken) is { } page
            ? await page.ActionsAsync(new ItemActionOptions { Trailer = true }, cancellationToken)
            : null;
}

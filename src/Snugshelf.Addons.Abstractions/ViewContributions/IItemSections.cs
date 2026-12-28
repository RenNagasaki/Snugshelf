using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Abstractions.ViewContributions;

/// <summary>
/// Ready sections of an item page (contract 1.7.0, host service, ADDONS.md 5.1): an item view or item slot section opens
/// the page of its request, picks sections, orders them and adds its own. A section the page returns is host content: it
/// may use host features an addon has no field for (the web page of a trailer), and the host judges its URLs as its own.
/// This holds only for the returned object. A copy (<c>with</c>), or a section built from its blocks, is content of the
/// addon without those features.
/// </summary>
public interface IItemSections
{
    /// <summary>
    /// The page of the item <paramref name="request"/> was made for, for its viewer and language. <c>null</c> for a request
    /// the host did not hand to an item view or item slot, a changed copy of one included.
    /// <paramref name="cancellationToken"/> covers everything the page reads.
    /// </summary>
    Task<IItemPage?> OpenAsync(AddonViewRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// One item page for one viewer (contract 1.7.0). Sections may be asked for in any order and at the same time. The
/// catalogue-backed sections (<see cref="GalleryAsync"/>, <see cref="SimilarAsync"/> and the trailer of
/// <see cref="ActionsAsync"/>) share one budget of 3 seconds from <see cref="IItemSections.OpenAsync"/> on: ask for them
/// first and await them last. After it they are left out, and a later request finds the answer.
/// </summary>
public interface IItemPage
{
    ItemSummary Item { get; }

    /// <summary>What "play" on the item starts for this viewer.</summary>
    Task<ItemPlayTarget> GetPlayTargetAsync(CancellationToken cancellationToken);

    /// <summary>The visible direct children of the item in their order.</summary>
    Task<IReadOnlyList<ItemSummary>> GetChildrenAsync(CancellationToken cancellationToken);

    /// <summary>The section <c>header</c>: title, meta line, overview, poster and the progress of the play target.</summary>
    Task<ViewSection> HeaderAsync(ItemHeaderOptions? options, CancellationToken cancellationToken);

    /// <summary>
    /// The section <c>actions</c>: the actions of <paramref name="options"/> that apply to the item and the viewer, always
    /// the watched toggle, and keep or stop keeping when the host's deletion rules concern the item.
    /// </summary>
    Task<ViewSection> ActionsAsync(ItemActionOptions options, CancellationToken cancellationToken);

    /// <summary>The picker of the media versions (id <c>versions</c>, no title), <c>null</c> with fewer than two.</summary>
    Task<ViewSection?> VersionsAsync(ItemSectionOptions? options, CancellationToken cancellationToken);

    /// <summary>The credits (id <c>cast</c>), <c>null</c> without any.</summary>
    Task<ViewSection?> CastAsync(ItemSectionOptions? options, CancellationToken cancellationToken);

    /// <summary>The images of the catalogue provider (id <c>gallery</c>), <c>null</c> without any or after the budget.</summary>
    Task<ViewSection?> GalleryAsync(ItemSectionOptions? options, CancellationToken cancellationToken);

    /// <summary>
    /// The sections <c>own-review</c> (when the viewer wrote one) and <c>reviews</c> titled <paramref name="title"/>
    /// (<c>null</c> = the host's title); empty for a kind without reviews.
    /// </summary>
    Task<IReadOnlyList<ViewSection>> ReviewsAsync(string? title, CancellationToken cancellationToken);

    /// <summary>The similar titles the viewer sees (id <c>similar</c>), <c>null</c> without any or after the budget.</summary>
    Task<ViewSection?> SimilarAsync(ItemSectionOptions? options, CancellationToken cancellationToken);

    /// <summary>The children of <see cref="ItemChildrenOptions.ParentId"/>, <c>null</c> when the viewer cannot see that item.</summary>
    Task<ViewSection?> ChildrenAsync(ItemChildrenOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// The document titled like the item with its backdrop (when the server shows backdrops) and <paramref name="sections"/>
    /// in this order as the same objects; <c>null</c> entries are left out.
    /// </summary>
    Task<ViewDocument> DocumentAsync(IReadOnlyList<ViewSection?> sections, CancellationToken cancellationToken);
}

/// <summary>What "play" on an item starts (contract 1.7.0).</summary>
public sealed record ItemPlayTarget
{
    /// <summary>The item to play: the page's own or one below it; <c>null</c> when nothing is playable.</summary>
    public Guid? ItemId { get; init; }

    /// <summary>Play continues at the viewer's position.</summary>
    public bool Resume { get; init; }

    /// <summary>The child a series page opens; may be set without a playable item. <c>null</c> on every other page.</summary>
    public Guid? OpenChildId { get; init; }

    /// <summary>The number of the group the target belongs to, <c>null</c> without one.</summary>
    public int? GroupNumber { get; init; }

    /// <summary>The number of the target within its group, <c>null</c> without one.</summary>
    public int? EntryNumber { get; init; }
}

/// <summary>What the header shows besides the item's own fields (contract 1.7.0).</summary>
public sealed record ItemHeaderOptions
{
    /// <summary>A literal text or a binding to the item model, for example <c>labels.subtitle</c>; <c>null</c> = none.</summary>
    public PropValue? Subtitle { get; init; }

    /// <summary>A localized text below the progress, for example what the play target is; <c>null</c> = none.</summary>
    public string? Caption { get; init; }
}

/// <summary>
/// The actions an item page offers (contract 1.7.0). The host leaves out what does not apply: play without a playable
/// file, a trailer the catalogue provider has none of or the server does not embed, recommending an item without a
/// catalogue id or that is no top-level title, a review the viewer may not write.
/// </summary>
public sealed record ItemActionOptions
{
    /// <summary>Play or resume the play target.</summary>
    public bool Play { get; init; }

    public bool Trailer { get; init; }

    public bool Favorite { get; init; }

    public bool Watchlist { get; init; }

    public bool Recommend { get; init; }

    public bool Review { get; init; }
}

/// <summary>Id and title of a host-built section (contract 1.7.0); <c>null</c> keeps the default of the method.</summary>
public sealed record ItemSectionOptions
{
    public string? Id { get; init; }

    public string? Title { get; init; }
}

/// <summary>A list of the children of an item (contract 1.7.0).</summary>
public sealed record ItemChildrenOptions
{
    /// <summary>The page's item or another item the viewer sees, usually one of its children.</summary>
    public required Guid ParentId { get; init; }

    /// <summary>The section id; <see cref="ViewSlots.ItemAfterChildren"/> follows a list with the id <c>children</c>.</summary>
    public required string SectionId { get; init => field = NonEmpty(value, nameof(SectionId)); }

    public string? Title { get; init; }

    /// <summary>The list block that holds one card per child.</summary>
    public string BlockType { get; init => field = NonEmpty(value, nameof(BlockType)); } = "list";

    /// <summary>The <c>style</c> of the cards (<c>landscape</c>, ...), <c>null</c> for the poster card.</summary>
    public string? CardStyle { get; init; }

    private static string NonEmpty(string value, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        return value;
    }
}

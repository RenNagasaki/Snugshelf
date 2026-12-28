using System.Text.Json;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Texts;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Video.Tests;

/// <summary>The host's item sections: every section carries the options it was asked with as JSON in its title.</summary>
internal sealed class FakeItemSections(ItemSummary item) : IItemSections, IItemPage
{
    public static readonly ItemActionOptions AllActions =
        new() { Play = true, Trailer = true, Favorite = true, Watchlist = true, Recommend = true, Review = true };

    public bool Visible { get; init; } = true;

    public ItemPlayTarget Target { get; init; } = new();

    public IReadOnlyList<ItemSummary> Children { get; init; } = [];

    public ItemSummary Item => item;

    public static string Asked(object? options) => JsonSerializer.Serialize(options, ViewJson.Options);

    public Task<IItemPage?> OpenAsync(AddonViewRequest request, CancellationToken cancellationToken) => Task.FromResult<IItemPage?>(Visible ? this : null);

    public Task<ItemPlayTarget> GetPlayTargetAsync(CancellationToken cancellationToken) => Task.FromResult(Target);

    public Task<IReadOnlyList<ItemSummary>> GetChildrenAsync(CancellationToken cancellationToken) => Task.FromResult(Children);

    public Task<ViewSection> HeaderAsync(ItemHeaderOptions? options, CancellationToken cancellationToken) => Task.FromResult(Section("header", options));

    public Task<ViewSection> ActionsAsync(ItemActionOptions options, CancellationToken cancellationToken) => Task.FromResult(Section("actions", options));

    public Task<ViewSection?> VersionsAsync(ItemSectionOptions? options, CancellationToken cancellationToken) => Optional("versions", options);

    public Task<ViewSection?> CastAsync(ItemSectionOptions? options, CancellationToken cancellationToken) => Optional("cast", options);

    public Task<ViewSection?> GalleryAsync(ItemSectionOptions? options, CancellationToken cancellationToken) => Optional("gallery", options);

    public Task<IReadOnlyList<ViewSection>> ReviewsAsync(string? title, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ViewSection>>([Section("own-review", title), Section("reviews", title)]);

    public Task<ViewSection?> SimilarAsync(ItemSectionOptions? options, CancellationToken cancellationToken) => Optional("similar", options);

    public Task<ViewSection?> ChildrenAsync(ItemChildrenOptions options, CancellationToken cancellationToken) => Optional(options.SectionId, options);

    public Task<ViewDocument> DocumentAsync(IReadOnlyList<ViewSection?> sections, CancellationToken cancellationToken) =>
        Task.FromResult(new ViewDocument { Format = 1, Route = $"item/{item.Id}", Lang = "en", Kind = ViewKind.Page, Sections = [.. sections.OfType<ViewSection>()] });

    private static Task<ViewSection?> Optional(string id, object? options) => Task.FromResult<ViewSection?>(Section(id, options));

    private static ViewSection Section(string id, object? options) =>
        new() { Id = id, Title = Asked(options), Block = new Block { Type = "text", V = 1 } };
}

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

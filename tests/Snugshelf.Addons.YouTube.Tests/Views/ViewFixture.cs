using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Texts;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>
/// The registered view contributions over a <see cref="LibraryFixture"/> with the shipped texts, called as the host does:
/// a fresh contributor per call, the values of its route and the caller's token.
/// </summary>
internal sealed class ViewFixture : IServiceProvider
{
    private static readonly IReadOnlyList<Registration> Registrations = RecordingBuilder.Configure(new YouTubeAddon()).Registrations;

    private static readonly JsonSerializerOptions Indented = new(ViewJson.Options) { WriteIndented = true };

    private readonly ShippedTexts _texts = new();
    private readonly YouTubeSections _sections;
    private readonly YouTubeLibraryPages _pages;

    public ViewFixture()
    {
        _sections = new YouTubeSections(_texts, Links);
        _pages = new YouTubeLibraryPages(Data.Service, _sections, Data.Account.Time);
    }

    public LibraryFixture Data { get; } = new();

    public FakeYouTube YouTube => Data.YouTube;

    public FakeViewLinks Links { get; } = new();

    public object? GetService(Type serviceType) =>
        serviceType == typeof(YouTubeSections) ? _sections
        : serviceType == typeof(YouTubeLibraryPages) ? _pages
        : serviceType == typeof(IAddonTexts) ? _texts
        : Data.GetService(serviceType);

    public Task<ViewDocument?> LibraryAsync(string language = "en", Guid? caller = null, CancellationToken? token = null) =>
        BuildAsync(nameof(IAddonBuilder.AddLibraryView), "youtube", $"library/{Data.Library}", language, [("id", $"{Data.Library}")], [], caller, token);

    public Task<ViewDocument?> VideosAsync(string? before = null, string language = "en", Guid? caller = null, Guid? library = null) =>
        PageAsync("library/{libraryId:guid}/videos", "videos", [], before is null ? [] : [("before", before)], language, caller, library);

    public Task<ViewDocument?> ChannelAsync(string channelId, string? page = null, string language = "en", Guid? caller = null, Guid? library = null) =>
        PageAsync("library/{libraryId:guid}/channel/{channelId}", $"channel/{channelId}", [("channelId", channelId)], page is null ? [] : [("page", page)],
            language, caller, library);

    public Task<ViewDocument?> PlaylistAsync(string playlistId, string language = "en", Guid? caller = null, Guid? library = null) =>
        PageAsync("library/{libraryId:guid}/playlist/{playlistId}", $"playlist/{playlistId}", [("playlistId", playlistId)], [], language, caller, library);

    public Task<ViewDocument?> SettingsAsync(string language = "en") =>
        BuildAsync(nameof(IAddonBuilder.AddSettingsTab), "youtube", "addon/snugshelf.youtube/settings/youtube", language, [], [], null, null);

    /// <summary>The document as the client reads it, one member per line.</summary>
    public static string Json(ViewDocument? document) => JsonSerializer.Serialize(Assert.IsType<ViewDocument>(document), Indented);

    /// <summary><paramref name="json"/> in the layout of <see cref="Json"/>.</summary>
    public static string Layout(string json) => JsonNode.Parse(json)!.ToJsonString(Indented);

    /// <summary>The title of the empty state of every section by section id.</summary>
    public static IEnumerable<(string Section, string? Text)> EmptyTexts(ViewDocument? document) =>
        Assert.IsType<ViewDocument>(document).Sections.Select(s => (s.Id, s.Empty!.Props!["title"].AsString()));

    public static ViewSection Section(ViewDocument? document, string id) => Assert.Single(Assert.IsType<ViewDocument>(document).Sections, s => s.Id == id);

    public static IEnumerable<string> Entries(ViewSection section, string member) => section.Data!.Items!.Select(i => i![member]!.GetValue<string>());

    private Task<ViewDocument?> PageAsync(string pattern, string path, (string, string)[] values, (string, string)[] query, string language, Guid? caller, Guid? library)
    {
        var id = library ?? Data.Library;
        return BuildAsync(nameof(IAddonBuilder.AddViewRoute), pattern, $"addon/snugshelf.youtube/library/{id}/{path}", language, [("libraryId", $"{id}"), .. values], query,
            caller, null);
    }

    private Task<ViewDocument?> BuildAsync(string method, string name, string route, string language, (string Name, string Value)[] values,
        (string Name, string Value)[] query, Guid? caller, CancellationToken? token)
    {
        var type = Assert.Single(Registrations, r => r.Method == method && (string)r.Arguments[0]! == name).Type!;
        var contributor = (IViewContributor)ActivatorUtilities.CreateInstance(this, type);
        var request = new AddonViewRequest
        {
            Viewer = new AddonViewer(caller ?? Data.User, false),
            AdminView = false,
            Language = language,
            Format = 1,
            Route = route,
            Values = values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal),
            Query = query.ToDictionary(q => q.Name, q => (IReadOnlyList<string>)[q.Value], StringComparer.Ordinal),
        };
        return contributor.BuildAsync(request, token ?? TestContext.Current.CancellationToken);
    }
}

/// <summary>Links as the host makes them; the web page belongs to the returned action object.</summary>
internal sealed class FakeViewLinks : IViewLinks
{
    private readonly Dictionary<EngineAction, PropValue> _pages = new(ReferenceEqualityComparer.Instance);

    public string GetWebUiUrl(string path) => "https://media.example.org" + path;

    public EngineAction WithWebPage(EngineAction action, PropValue url)
    {
        var marked = action with { };
        lock (_pages)
            _pages.Add(marked, url);
        return marked;
    }

    /// <summary>The binding of the web page of exactly this action, <c>null</c> without one.</summary>
    public string? WebPageOf(ViewAction? action) => action is EngineAction engine && _pages.TryGetValue(engine, out var url) ? ((Binding)url).Path.Value : null;
}

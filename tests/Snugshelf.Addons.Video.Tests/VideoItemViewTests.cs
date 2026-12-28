using System.Text.Json;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Video.Tests;

public sealed class VideoItemViewTests
{
    private static readonly Guid Library = new("00000000-0000-0000-0000-0000000000aa");
    private static readonly ItemSummary FirstSeason = Item(1, "season", "Season 1");
    private static readonly ItemSummary SecondSeason = Item(2, "season", "Season 2");

    private static ItemSummary Item(int number, string kind, string title) =>
        new(new Guid(number, 0, 0, new byte[8]), Library, kind, title, null, []);

    private static async Task<ViewDocument?> Build(IViewContributor view, string language = "en") =>
        await view.BuildAsync(
            new AddonViewRequest { Viewer = new AddonViewer(Guid.Empty, false), AdminView = false, Language = language, Format = 1, Route = "item/x" },
            TestContext.Current.CancellationToken);

    private static string? Title(ViewDocument? document, string section) => document!.Sections.Single(s => s.Id == section).Title;

    [Fact]
    public async Task A_movie_shows_every_section_in_order_with_all_title_actions()
    {
        var document = await Build(new MovieView(new FakeItemSections(Item(9, "movie", "Heat"))));

        Assert.Equal(["header", "actions", "versions", "cast", "gallery", "own-review", "reviews", "similar"], document!.Sections.Select(s => s.Id));
        Assert.Equal(FakeItemSections.Asked(FakeItemSections.AllActions), Title(document, "actions"));
        Assert.Equal("null", Title(document, "header"));
    }

    [Theory]
    [InlineData("en", "Season 2 \u2013 Episode 5", "Seasons")]
    [InlineData("de", "Staffel 2 \u2013 Folge 5", "Staffeln")]
    public async Task A_show_opens_the_season_of_the_play_target(string language, string caption, string seasons)
    {
        var page = new FakeItemSections(Item(9, "show", "Dark"))
        {
            Children = [FirstSeason, SecondSeason],
            Target = new ItemPlayTarget { OpenChildId = SecondSeason.Id, GroupNumber = 2, EntryNumber = 5 },
        };

        var document = await Build(new ShowView(page, new ShippedTexts()), language);

        Assert.Equal(["header", "actions", "seasons", "episodes", "cast", "gallery", "own-review", "reviews"], document!.Sections.Select(s => s.Id));
        Assert.Equal(FakeItemSections.Asked(new ItemHeaderOptions { Caption = caption }), Title(document, "header"));
        Assert.Equal(FakeItemSections.Asked(FakeItemSections.AllActions), Title(document, "actions"));
        Assert.Equal(FakeItemSections.Asked(EpisodesOf(SecondSeason.Id, "Season 2")), Title(document, "episodes"));
        var picker = document.Sections.Single(s => s.Id == "seasons");
        Assert.Equal(
            $$$"""
            {"id":"seasons","title":"{{{seasons}}}","block":{"type":"seasonPicker","v":1,"props":{"selected":"{{{SecondSeason.Id}}}","tabs":[{"key":"{{{FirstSeason.Id}}}","label":"Season 1","route":"item/{{{FirstSeason.Id}}}"},{"key":"{{{SecondSeason.Id}}}","label":"Season 2","route":"item/{{{SecondSeason.Id}}}"}]}},"staleOn":["library-changed:{{{Library}}}"],"a11y":{"heading":2}}
            """,
            JsonSerializer.Serialize(picker, ViewJson.Options));
    }

    [Fact]
    public async Task A_show_without_a_known_open_season_opens_the_first_and_has_no_caption()
    {
        var page = new FakeItemSections(Item(9, "show", "Dark"))
        {
            Children = [FirstSeason, SecondSeason],
            Target = new ItemPlayTarget { OpenChildId = Item(77, "season", "gone").Id, EntryNumber = 5 },
        };

        var document = await Build(new ShowView(page, new ShippedTexts()));

        Assert.Equal(FakeItemSections.Asked(new ItemHeaderOptions()), Title(document, "header"));
        Assert.Equal(FakeItemSections.Asked(EpisodesOf(FirstSeason.Id, "Season 1")), Title(document, "episodes"));
    }

    [Fact]
    public async Task A_show_without_seasons_has_no_picker_and_no_episodes()
    {
        var document = await Build(new ShowView(new FakeItemSections(Item(9, "show", "Dark")), new ShippedTexts()));

        Assert.Equal(["header", "actions", "cast", "gallery", "own-review", "reviews"], document!.Sections.Select(s => s.Id));
    }

    [Theory]
    [InlineData("en", "Episode 5", "Episodes")]
    [InlineData("de", "Folge 5", "Folgen")]
    public async Task A_season_lists_its_episodes_and_names_the_next_one(string language, string caption, string title)
    {
        var page = new FakeItemSections(SecondSeason) { Target = new ItemPlayTarget { GroupNumber = 2, EntryNumber = 5 } };

        var document = await Build(new SeasonView(page, new ShippedTexts()), language);

        Assert.Equal(["header", "actions", "episodes"], document!.Sections.Select(s => s.Id));
        Assert.Equal(FakeItemSections.Asked(new ItemHeaderOptions { Caption = caption }), Title(document, "header"));
        Assert.Equal(FakeItemSections.Asked(new ItemActionOptions { Play = true }), Title(document, "actions"));
        Assert.Equal(FakeItemSections.Asked(EpisodesOf(SecondSeason.Id, title)), Title(document, "episodes"));
    }

    [Fact]
    public async Task An_episode_shows_its_code_and_a_clip_the_top_shelf_action_instead()
    {
        var episode = await Build(new EpisodeView(new FakeItemSections(Item(9, "episode", "Secrets"))));
        var clip = await Build(new EpisodeView(new FakeItemSections(Item(9, "clip", "Spot"))));

        Assert.Equal(["header", "actions", "versions"], episode!.Sections.Select(s => s.Id));
        Assert.Equal(["header", "actions", "versions"], clip!.Sections.Select(s => s.Id));
        Assert.Equal(FakeItemSections.Asked(new ItemHeaderOptions { Subtitle = PropValue.Bind("labels.subtitle") }), Title(episode, "header"));
        Assert.Equal(FakeItemSections.Asked(new ItemActionOptions { Play = true }), Title(episode, "actions"));
        Assert.Equal(FakeItemSections.Asked(new ItemHeaderOptions()), Title(clip, "header"));
        Assert.Equal(FakeItemSections.Asked(new ItemActionOptions { Play = true, Favorite = true }), Title(clip, "actions"));
    }

    [Fact]
    public async Task A_page_the_host_does_not_open_gives_no_document()
    {
        var hidden = new FakeItemSections(Item(9, "movie", "Heat")) { Visible = false };
        IViewContributor[] views =
            [new MovieView(hidden), new ShowView(hidden, new ShippedTexts()), new SeasonView(hidden, new ShippedTexts()), new EpisodeView(hidden)];

        foreach (var view in views)
            Assert.Null(await Build(view));
    }

    private static ItemChildrenOptions EpisodesOf(Guid season, string title) =>
        new() { ParentId = season, SectionId = "episodes", Title = title, BlockType = "episodeList", CardStyle = "landscape" };
}

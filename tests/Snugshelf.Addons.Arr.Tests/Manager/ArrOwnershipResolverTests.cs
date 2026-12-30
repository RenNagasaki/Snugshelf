using Snugshelf.Addons.Abstractions.Managers;

namespace Snugshelf.Addons.Arr.Tests;

public sealed class ArrOwnershipResolverTests
{
    private static readonly Guid Radarr = new("00000000-0000-7000-8000-00000000a001");
    private static readonly Guid Radarr4K = new("00000000-0000-7000-8000-00000000a002");
    private static readonly Dictionary<string, string> NoIds = [];

    private static ArrEntryIds Movie(int id, string? localPath, int? tmdb = null, string? imdb = null) =>
        new(ArrEntryKind.Movie, id, Monitored: true, tmdb, null, imdb, localPath, localPath);

    private static ArrFile File(int id, int owner, string localPath) => new(id, owner, localPath, localPath, 1000, null);

    private static ArrOwnershipSource Source(
        Guid instance, IReadOnlyList<ArrEntryIds> entries, IReadOnlyList<ArrFile>? files = null, ArrInstanceState state = ArrInstanceState.Ok) =>
        new(instance, state, entries, files ?? []);

    private static OwnershipResult Resolve(ArrOwnershipResolver resolver, string path, Dictionary<string, string>? ids = null) =>
        resolver.Resolve(new OwnershipQuery(path, ids ?? NoIds));

    [Fact]
    public void Exact_file_match_decides_between_two_instances_in_the_same_folder()
    {
        var resolver = new ArrOwnershipResolver(
        [
            Source(Radarr, [Movie(10, "/media/movies/Dune (2021)", tmdb: 438631)],
                [File(100, 10, "/media/movies/Dune (2021)/Dune (2021) - 1080p.mkv")]),
            Source(Radarr4K, [Movie(20, "/media/movies/Dune (2021)", tmdb: 438631)],
                [File(200, 20, "/media/movies/Dune (2021)/Dune (2021) - 2160p.mkv")]),
        ]);

        Assert.Equal(OwnershipResult.Owned(Radarr4K, "20", "200"), Resolve(resolver, "/media/movies/Dune (2021)/Dune (2021) - 2160p.mkv"));
        Assert.Equal(OwnershipResult.Owned(Radarr, "10", "100"), Resolve(resolver, "/media/movies/Dune (2021)/Dune (2021) - 1080p.mkv"));
    }

    [Fact]
    public void Equal_entry_paths_without_a_file_match_are_ambiguous()
    {
        var resolver = new ArrOwnershipResolver(
        [
            Source(Radarr, [Movie(10, "/media/movies/Dune (2021)")]),
            Source(Radarr4K, [Movie(20, "/media/movies/Dune (2021)")]),
        ]);

        Assert.Equal(OwnershipResult.Ambiguous, Resolve(resolver, "/media/movies/Dune (2021)/Dune (2021) - Extended.mkv"));
        Assert.Equal(
            [new ArrOwnershipCandidate(Radarr, 10), new ArrOwnershipCandidate(Radarr4K, 20)],
            resolver.Candidates("/media/movies/Dune (2021)/Dune (2021) - Extended.mkv"));
    }

    [Fact]
    public void Files_added_later_resolve_a_tie()
    {
        var resolver = new ArrOwnershipResolver(
        [
            Source(Radarr, [Movie(1, "/media/tv/One Piece")]),
            Source(Radarr4K, [Movie(2, "/media/tv/One Piece")]),
        ]);
        const string episode = "/media/tv/One Piece/Season 21/One Piece - S21E01.mkv";
        Assert.False(resolver.HasFileMatch(episode));

        resolver.AddFiles(Radarr4K, [File(77, 2, episode)]);

        Assert.True(resolver.HasFileMatch(episode));
        Assert.Equal(OwnershipResult.Owned(Radarr4K, "2", "77"), Resolve(resolver, episode));
    }

    [Fact]
    public void The_deepest_entry_wins_and_a_sibling_prefix_is_not_a_parent()
    {
        var resolver = new ArrOwnershipResolver(
        [
            Source(Radarr, [Movie(1, "/media/tv")]),
            Source(Radarr4K, [Movie(2, "/media/tv/One Piece")]),
        ]);

        Assert.Equal(OwnershipResult.Owned(Radarr4K, "2"), Resolve(resolver, "/media/tv/One Piece/Season 01/e01.mkv"));
        Assert.Equal(OwnershipResult.Owned(Radarr, "1"), Resolve(resolver, "/media/tv/Other/e01.mkv"));
        Assert.Equal(OwnershipResult.None, Resolve(resolver, "/media/tv2/One Piece/e01.mkv"));
        Assert.Empty(resolver.Candidates("/media/tv2/One Piece/e01.mkv"));
    }

    [Fact]
    public void Trailing_slashes_and_unicode_forms_still_match()
    {
        const string composed = "/media/movies/Am\u00e9lie (2001)";
        const string decomposed = "/media/movies/Ame\u0301lie (2001)";
        var resolver = new ArrOwnershipResolver([Source(Radarr, [Movie(5, composed + "/")])]);

        Assert.Equal(OwnershipResult.Owned(Radarr, "5"), Resolve(resolver, decomposed + "/Amelie.mkv"));
        Assert.Equal(OwnershipResult.Owned(Radarr, "5"), Resolve(resolver, composed + "//Amelie.mkv"));
    }

    [Fact]
    public void No_candidate_with_every_instance_answering_is_none()
    {
        var resolver = new ArrOwnershipResolver([Source(Radarr, [Movie(1, "/media/movies/Dune (2021)", tmdb: 438631)])]);

        Assert.Equal(OwnershipResult.None, Resolve(resolver, "/media/movies/Heat (1995)/Heat.mkv", new() { ["tmdb"] = "949" }));
    }

    [Theory]
    [InlineData(nameof(ArrInstanceState.Unreachable))]
    [InlineData(nameof(ArrInstanceState.KeyUnreadable))]
    public void No_candidate_with_an_instance_down_is_unknown(string state)
    {
        var resolver = new ArrOwnershipResolver(
        [
            Source(Radarr, [Movie(1, "/media/movies/Dune (2021)")]),
            Source(Radarr4K, [], state: Enum.Parse<ArrInstanceState>(state)),
        ]);

        Assert.False(resolver.Complete);
        Assert.Equal(OwnershipResult.Unknown, Resolve(resolver, "/media/movies/Heat (1995)/Heat.mkv"));
    }

    [Fact]
    public void A_single_candidate_with_an_instance_down_is_unknown_but_an_exact_file_match_is_owned()
    {
        var resolver = new ArrOwnershipResolver(
        [
            Source(Radarr, [Movie(1, "/media/movies/Dune (2021)")], [File(9, 1, "/media/movies/Dune (2021)/Dune.mkv")]),
            Source(Radarr4K, [], state: ArrInstanceState.Unreachable),
        ]);

        Assert.Equal(OwnershipResult.Owned(Radarr, "1", "9"), Resolve(resolver, "/media/movies/Dune (2021)/Dune.mkv"));
        Assert.Equal(OwnershipResult.Unknown, Resolve(resolver, "/media/movies/Dune (2021)/Dune - Extended.mkv"));
    }

    [Fact]
    public void An_unmapped_entry_with_the_same_tmdb_id_makes_it_unknown()
    {
        var resolver = new ArrOwnershipResolver(
        [
            Source(Radarr, [Movie(1, "/media/movies/Dune (2021)"), Movie(2, null, tmdb: 949)]),
        ]);

        Assert.Equal(OwnershipResult.Unknown, Resolve(resolver, "/media/movies/Heat (1995)/Heat.mkv", new() { ["tmdb"] = "949" }));
        Assert.Equal(OwnershipResult.None, Resolve(resolver, "/media/movies/Ronin (1998)/Ronin.mkv", new() { ["tmdb"] = "8195" }));
    }

    [Fact]
    public void An_item_without_ids_is_unknown_while_any_entry_is_unmapped()
    {
        var resolver = new ArrOwnershipResolver([Source(Radarr, [Movie(2, null, tmdb: 949)])]);

        Assert.Equal(OwnershipResult.Unknown, Resolve(resolver, "/media/movies/Heat (1995)/Heat.mkv"));
    }

    [Fact]
    public void Contradicting_ids_are_unknown_and_matching_ids_are_owned()
    {
        var resolver = new ArrOwnershipResolver([Source(Radarr, [Movie(1, "/media/movies/Dune (2021)", tmdb: 438631, imdb: "tt1160419")])]);
        const string file = "/media/movies/Dune (2021)/Dune.mkv";

        Assert.Equal(OwnershipResult.Unknown, Resolve(resolver, file, new() { ["tmdb"] = "841" }));
        Assert.Equal(OwnershipResult.Owned(Radarr, "1"), Resolve(resolver, file, new() { ["tmdb"] = "438631", ["imdb"] = "TT1160419" }));
        Assert.Equal(OwnershipResult.Owned(Radarr, "1"), Resolve(resolver, file, new() { ["tvdb"] = "5" }));
    }

    [Fact]
    public void The_same_file_reported_by_two_instances_is_ambiguous()
    {
        const string file = "/media/movies/Dune (2021)/Dune.mkv";
        var resolver = new ArrOwnershipResolver(
        [
            Source(Radarr, [Movie(1, "/media/movies/Dune (2021)")], [File(9, 1, file)]),
            Source(Radarr4K, [Movie(2, "/media/movies/Dune (2021)")], [File(8, 2, file)]),
        ]);

        Assert.Equal(OwnershipResult.Ambiguous, Resolve(resolver, file));
    }

    [Fact]
    public void A_relative_query_path_is_unknown()
    {
        var resolver = new ArrOwnershipResolver([Source(Radarr, [Movie(1, "/media/movies/Dune (2021)")])]);

        Assert.Equal(OwnershipResult.Unknown, Resolve(resolver, "movies/Dune (2021)/Dune.mkv"));
    }
}

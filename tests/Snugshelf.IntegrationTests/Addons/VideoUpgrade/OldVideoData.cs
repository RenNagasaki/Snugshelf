using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;

namespace Snugshelf.IntegrationTests.Addons.VideoUpgrade;

/// <summary>
/// What an image with the built-in video types left in its database, written without a host: a movies, a shows and a clips
/// library with settings, items with files, user states, two armed rules with a pending candidate and a channel whose
/// fillers draw only from the clips library. Type names, kinds and settings are literals of the stored format and must
/// not follow renamed constants. There is no <c>AddonState</c> row.
/// </summary>
internal sealed record OldVideoData(Guid Movies, Guid Shows, Guid Clips, Guid Movie, Guid Show, Guid Season, Guid Episode, Guid Clip, Guid Reader,
    Guid MovieRule, Guid ShowRule, Guid Candidate, Guid Channel)
{
    public const string MovieSettings = """{"Anime":true,"Language":"de-DE"}""";
    public const string ShowSettings = """{"EpisodeOrdering":"tmdb.aired","FileNumbering":"tmdb.aired","Language":"en-US"}""";
    public const string ClipSettings = """{"DefaultAgeRating":12}""";

    public static readonly DateTimeOffset SeededAt = new(2026, 11, 1, 18, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<OldVideoData> SeedAsync(TestDatabase db)
    {
        await using var context = db.CreateContexts().CreateDbContext();
        var user = new User { Name = "reader", NameKey = User.NormalizeName("reader"), Role = UserRole.User, CreatedAt = SeededAt };
        var movies = Library("Movies", "movies", MovieSettings, db);
        var shows = Library("Shows", "shows", ShowSettings, db);
        var clips = Library("Clips", "clips", ClipSettings, db);
        context.AddRange(user, movies, shows, clips);
        context.UserLibraryAccess.AddRange(new[] { movies, shows, clips }.Select(l => new UserLibraryAccess { UserId = user.Id, LibraryId = l.Id }));

        var movie = Item(movies, "movie", "Heat", year: 1995);
        var show = Item(shows, "show", "Dark", year: 2017, extra: """{"EpisodeOrdering":"file"}""");
        var season = Item(shows, "season", "Season 1", show, index: 1);
        var episode = Item(shows, "episode", "Secrets", season, index: 1, parentIndex: 1);
        var clip = Item(clips, "clip", "Ad");
        context.Items.AddRange(movie, show, season, episode, clip);
        foreach (var item in new[] { movie, episode, clip })
        {
            var library = item.LibraryId == movies.Id ? movies : item.LibraryId == shows.Id ? shows : clips;
            var version = new MediaVersion { ItemId = item.Id, Container = "mkv", Width = 1920, Height = 1080, Runtime = TimeSpan.FromMinutes(5) };
            var file = new MediaFile
            {
                MediaVersionId = version.Id, LibraryFolderId = library.Folders[0].Id, Path = Path.Combine(library.Folders[0].Path, item.Title + ".mkv"),
                Size = 1_000, MTime = SeededAt, ChaptersProbedAt = SeededAt,
            };
            // Fully probed as after a scan, or the start queues the stream-details backfill.
            var stream = new MediaStream
            {
                MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264", Profile = "High", Level = 41, BitDepth = 8, Width = 1920,
                Height = 1080, FrameRate = 24,
            };
            context.AddRange(version, file, stream);
        }
        context.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = "949" });
        context.ClipTags.Add(new ClipTag { ItemId = clip.Id, Tag = "ads", Source = ClipTagSource.Folder });
        context.ItemThemes.Add(new ItemTheme
        {
            ItemId = show.Id, SourceName = "snugshelf:tvthemes", State = ThemeState.Downloaded, Path = "334824.mp3", Size = 500, UpdatedAt = SeededAt,
        });

        context.UserItemStates.AddRange(
            new UserItemState
            {
                UserId = user.Id, ItemId = movie.Id, Watched = true, WatchedChangedAt = SeededAt, PlayCount = 2, LastPlayedAt = SeededAt, Favorite = true,
                Rating = 9, UpdatedAt = SeededAt,
            },
            new UserItemState { UserId = user.Id, ItemId = episode.Id, PositionTicks = TimeSpan.FromMinutes(3).Ticks, LastPlayedAt = SeededAt, UpdatedAt = SeededAt });
        context.PlayEvents.Add(new PlayEvent { UserId = user.Id, ItemId = movie.Id, PlayedAt = SeededAt, Origin = PlayOrigin.Session });
        context.KeepMarks.Add(new KeepMark { UserId = user.Id, ItemId = show.Id, CreatedAt = SeededAt });

        var movieRule = ArmedRule("Old movies", CleanupScope.Movie);
        var showRule = ArmedRule("Old shows", CleanupScope.Show);
        var candidate = new CleanupCandidate
        {
            ItemId = movie.Id, LibraryId = movies.Id, Action = CleanupAction.MoveToTrash, DeleteAt = SeededAt.AddYears(1), Bytes = 1_000,
            CreatedAt = SeededAt, ChangedAt = SeededAt,
        };
        context.AddRange(movieRule, showRule, candidate,
            new CleanupRuleLibrary { RuleId = movieRule.Id, LibraryId = movies.Id },
            new CleanupRuleLibrary { RuleId = showRule.Id, LibraryId = shows.Id },
            new CleanupCandidateRule { CandidateId = candidate.Id, RuleId = movieRule.Id });

        var channel = new Channel
        {
            Number = 1, Name = "Evening", OwnerUserId = user.Id, Visibility = ChannelVisibility.AllUsers, Epoch = SeededAt, TimeZone = "UTC",
            ProfileKey = "1080p", CreatedAt = SeededAt, UpdatedAt = SeededAt,
        };
        var block = new ScheduleBlock { ChannelId = channel.Id, Days = (WeekDays)127, StartLocal = new TimeOnly(0, 0) };
        context.AddRange(channel, block,
            new ScheduleEntry { BlockId = block.Id, SourceKind = ScheduleSourceKind.Movie, SourceItemId = movie.Id });
        foreach (var role in new[] { FillerRole.PreRoll, FillerRole.Tail })
        {
            var preset = new FillerPreset
            {
                OwnerUserId = user.Id, Name = "Ads " + role, Role = role, ClipLibraryId = clips.Id, ClipTag = "ads", CreatedAt = SeededAt, UpdatedAt = SeededAt,
            };
            context.AddRange(preset, new ChannelFiller { ChannelId = channel.Id, Role = role, FillerPresetId = preset.Id });
        }
        await context.SaveChangesAsync(Ct);
        Assert.False(await context.AddonStates.AnyAsync(Ct));
        return new OldVideoData(movies.Id, shows.Id, clips.Id, movie.Id, show.Id, season.Id, episode.Id, clip.Id, user.Id, movieRule.Id, showRule.Id,
            candidate.Id, channel.Id);
    }

    private static Library Library(string name, string type, string settings, TestDatabase db)
    {
        var library = new Library { Name = name, Type = type, Settings = settings, CreatedAt = SeededAt };
        library.Folders.Add(new LibraryFolder { Path = Path.Combine(db.Root, "media", type), InitialScanCompletedAt = SeededAt });
        return library;
    }

    private static Item Item(Library library, string kind, string title, Item? parent = null, int? year = null, int? index = null, int? parentIndex = null,
        string extra = "{}") => new()
    {
        LibraryId = library.Id, Kind = ItemKind.FromStored(kind), Title = title, SortTitle = title, ParentId = parent?.Id, Year = year, IndexNumber = index,
        ParentIndexNumber = parentIndex, ExtraJson = extra, AddedAt = SeededAt, AddedAtSource = AddedAtSource.Scan, CreatedAt = SeededAt, UpdatedAt = SeededAt,
    };

    private static CleanupRule ArmedRule(string name, CleanupScope scope) => new()
    {
        Name = name, NameKey = User.NormalizeName(name), DryRun = false, ArmedAt = SeededAt, Scope = scope, Action = CleanupAction.MoveToTrash,
        Conditions = """{"group":"and","children":[{"field":"addedDaysAgo","op":">","value":3650}]}""", CreatedAt = SeededAt, ChangedAt = SeededAt,
    };
}

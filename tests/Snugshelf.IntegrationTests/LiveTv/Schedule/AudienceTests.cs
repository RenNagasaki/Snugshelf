using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Events;
using Snugshelf.Streaming.LiveTv.Schedule.Audience;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// <see cref="ChannelAudienceLoader"/> (one query per call, clip libraries left out of <c>LibraryIds</c>) and
/// <see cref="ChannelEvents"/> (an audience change is <c>updated</c> plus <c>removed</c> with the snapshot before). Both providers.
/// </summary>
public sealed class AudienceTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private sealed record Graph(Guid OwnerId, Guid FirstMemberId, Guid SecondMemberId, Guid MoviesId, Guid ShowsId, Guid ClipsId,
        Guid SelectedId, Guid PublicId);

    private static User NewUser(string name) => new() { Name = name, NameKey = name.ToUpperInvariant(), CreatedAt = T0 };

    private static Snugshelf.Core.Entities.Channel NewChannel(Guid ownerId, int number, ChannelVisibility visibility) => new()
    {
        Number = number, Name = $"Channel {number}", OwnerUserId = ownerId, Visibility = visibility, Playback = ChannelPlayback.Default,
        Seed = 42, Epoch = T0, TimeZone = "Europe/Berlin", ProfileKey = "1080p", CreatedAt = T0, UpdatedAt = T0,
    };

    private static async Task<Graph> SeedAsync(SnugshelfDbContextFactory contexts)
    {
        await using var db = contexts.CreateDbContext();
        var owner = NewUser("owner");
        var first = NewUser("first");
        var second = NewUser("second");
        var outsider = NewUser("outsider");
        var movies = new Library { Name = "Movies", Type = "movies", CreatedAt = T0 };
        var shows = new Library { Name = "Shows", Type = "shows", CreatedAt = T0 };
        var clips = new Library { Name = "Ads", Type = "clips", CreatedAt = T0 };
        var selected = NewChannel(owner.Id, 1, ChannelVisibility.Selected);
        selected.AgeRating = 12;
        selected.HasUnrated = true;
        selected.RatingStale = true;
        var open = NewChannel(owner.Id, 2, ChannelVisibility.AllUsers);
        db.Users.AddRange(owner, first, second, outsider);
        db.Libraries.AddRange(movies, shows, clips);
        db.Channels.AddRange(selected, open);
        db.ChannelMembers.AddRange(
            new ChannelMember { ChannelId = selected.Id, UserId = first.Id },
            new ChannelMember { ChannelId = selected.Id, UserId = second.Id });
        db.ChannelLibraries.AddRange(
            new ChannelLibrary { ChannelId = selected.Id, LibraryId = movies.Id },
            new ChannelLibrary { ChannelId = selected.Id, LibraryId = shows.Id },
            new ChannelLibrary { ChannelId = selected.Id, LibraryId = clips.Id, IsClipLibrary = true });
        await db.SaveChangesAsync(Ct);
        return new Graph(owner.Id, first.Id, second.Id, movies.Id, shows.Id, clips.Id, selected.Id, open.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Snapshot_of_a_selected_channel_has_members_rating_and_non_clip_libraries_in_one_query(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var counter = new ScheduleQueryCounter();
        var contexts = counter.Contexts(database);
        await new DatabaseMigrator(contexts, TimeProvider.System).MigrateAsync(Ct);
        var g = await SeedAsync(contexts);
        var loader = new ChannelAudienceLoader();
        await using var db = contexts.CreateDbContext();

        ChannelWithAudience? row = null;
        var queries = await counter.CountAsync(async () => row = await loader.LoadChannelAsync(db, g.SelectedId, Ct));

        Assert.Equal(1, queries);
        Assert.NotNull(row);
        Assert.Equal(1, row.Channel.Number);
        Assert.Equal("Europe/Berlin", row.Channel.TimeZone);
        var audience = row.Audience;
        Assert.Equal(g.OwnerId, audience.OwnerUserId);
        Assert.Equal(ChannelVisibility.Selected, audience.Visibility);
        Assert.Equal(12, audience.AgeRating);
        Assert.True(audience.HasUnrated);
        Assert.True(audience.RatingStale);
        Assert.Equal(new[] { g.FirstMemberId, g.SecondMemberId }.Order(), audience.MemberIds.Order());
        Assert.Equal(new[] { g.MoviesId, g.ShowsId }.Order(), audience.LibraryIds.Order());
        Assert.DoesNotContain(g.ClipsId, audience.LibraryIds);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Many_channels_load_in_one_query_and_unknown_ids_are_left_out(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var counter = new ScheduleQueryCounter();
        var contexts = counter.Contexts(database);
        await new DatabaseMigrator(contexts, TimeProvider.System).MigrateAsync(Ct);
        var g = await SeedAsync(contexts);
        var loader = new ChannelAudienceLoader();
        await using var db = contexts.CreateDbContext();
        var unknown = Guid.CreateVersion7();

        IReadOnlyDictionary<Guid, ChannelAudience> audiences = new Dictionary<Guid, ChannelAudience>();
        var queries = await counter.CountAsync(async () => audiences = await loader.LoadAsync(db, [g.SelectedId, g.PublicId, unknown], Ct));

        Assert.Equal(1, queries);
        Assert.Equal(new[] { g.SelectedId, g.PublicId }.Order(), audiences.Keys.Order());
        var open = audiences[g.PublicId];
        Assert.Equal(ChannelVisibility.AllUsers, open.Visibility);
        Assert.Empty(open.MemberIds);
        Assert.Empty(open.LibraryIds);
        Assert.Null(open.AgeRating);
        Assert.False(open.HasUnrated);
        Assert.False(open.RatingStale);
        Assert.Equal(2, audiences[g.SelectedId].MemberIds.Count);
        Assert.Null(await loader.LoadAsync(db, unknown, Ct));
        Assert.Empty(await loader.LoadAsync(db, Array.Empty<Guid>(), Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Snapshot_follows_a_narrowing_and_a_member_seeing_it_before_loses_it_after(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        await new DatabaseMigrator(contexts, TimeProvider.System).MigrateAsync(Ct);
        var g = await SeedAsync(contexts);
        var loader = new ChannelAudienceLoader();
        await using var db = contexts.CreateDbContext();
        var before = (await loader.LoadAsync(db, g.PublicId, Ct))!;
        var channel = await db.Channels.FindAsync([g.PublicId], Ct);
        channel!.Visibility = ChannelVisibility.Private;
        await db.SaveChangesAsync(Ct);

        var after = (await loader.LoadAsync(db, g.PublicId, Ct))!;

        var viewer = new Snugshelf.Core.Items.ItemViewer(g.FirstMemberId, false, new HashSet<Guid>(), null, UnratedPolicy.Show);
        Assert.True(ChannelAccess.CanSee(viewer, before));
        Assert.False(ChannelAccess.CanSee(viewer, after));
        Assert.False(ChannelEvents.SameAudience(before, after));
    }

    [Fact]
    public void Updated_with_an_unchanged_audience_publishes_only_updated()
    {
        var (events, recorded) = Recording();
        var channelId = Guid.CreateVersion7();
        var before = Audience(ChannelVisibility.Selected, [Guid.Parse("00000000-0000-0000-0000-000000000001")]);
        var after = Audience(ChannelVisibility.Selected, [Guid.Parse("00000000-0000-0000-0000-000000000001")]);

        events.Updated(channelId, before, after);

        Assert.Equal([new ChannelClientEvent(channelId, ChannelChange.Updated, after)], recorded);
    }

    [Fact]
    public void Updated_with_a_changed_audience_publishes_updated_then_removed_with_before()
    {
        var (events, recorded) = Recording();
        var channelId = Guid.CreateVersion7();
        var before = Audience(ChannelVisibility.AllUsers, []);
        var after = Audience(ChannelVisibility.Private, []);

        events.Updated(channelId, before, after);

        Assert.Equal(
        [
            new ChannelClientEvent(channelId, ChannelChange.Updated, after),
            new ChannelClientEvent(channelId, ChannelChange.Removed, after, before),
        ], recorded);
    }

    [Fact]
    public void Every_field_of_the_audience_counts_as_a_change()
    {
        var member = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var library = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var basis = new ChannelAudience(Guid.Empty, ChannelVisibility.Selected, new HashSet<Guid> { member }, 12, false, false, new HashSet<Guid> { library });

        Assert.True(ChannelEvents.SameAudience(basis, basis with { MemberIds = new HashSet<Guid> { member }, LibraryIds = new HashSet<Guid> { library } }));
        Assert.False(ChannelEvents.SameAudience(basis, basis with { OwnerUserId = member }));
        Assert.False(ChannelEvents.SameAudience(basis, basis with { Visibility = ChannelVisibility.AllUsers }));
        Assert.False(ChannelEvents.SameAudience(basis, basis with { MemberIds = new HashSet<Guid>() }));
        Assert.False(ChannelEvents.SameAudience(basis, basis with { AgeRating = 16 }));
        Assert.False(ChannelEvents.SameAudience(basis, basis with { AgeRating = null }));
        Assert.False(ChannelEvents.SameAudience(basis, basis with { HasUnrated = true }));
        Assert.False(ChannelEvents.SameAudience(basis, basis with { RatingStale = true }));
        Assert.False(ChannelEvents.SameAudience(basis, basis with { LibraryIds = new HashSet<Guid> { library, member } }));
    }

    [Fact]
    public void Programs_and_removed_carry_the_right_snapshots()
    {
        var (events, recorded) = Recording();
        var channelId = Guid.CreateVersion7();
        var audience = Audience(ChannelVisibility.AllUsers, []);

        events.Programs(channelId, audience);
        events.Removed(channelId, audience);

        Assert.Equal(
        [
            new ChannelClientEvent(channelId, ChannelChange.Programs, audience),
            new ChannelClientEvent(channelId, ChannelChange.Removed, null, audience),
        ], recorded);
    }

    private static ChannelAudience Audience(ChannelVisibility visibility, Guid[] members) =>
        new(Guid.Empty, visibility, members.ToHashSet(), null, false, false, new HashSet<Guid>());

    private static (ChannelEvents Events, List<ChannelClientEvent> Recorded) Recording()
    {
        var bus = new InProcessEventBus(NullLogger<InProcessEventBus>.Instance);
        var recorded = new List<ChannelClientEvent>();
        bus.Subscribe<ChannelClientEvent>(recorded.Add);
        return (new ChannelEvents(bus), recorded);
    }
}

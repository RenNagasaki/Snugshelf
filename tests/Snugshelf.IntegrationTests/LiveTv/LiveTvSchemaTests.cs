using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.LiveTv;

/// <summary>
/// Schema of Live TV (LIVE_TV "Contracts for wave 0", D136): FK behaviors, unique and partial indexes, the per-device
/// session indexes, version columns and the session role of rows that existed before <c>AddLiveTv</c>. Both providers.
/// </summary>
public sealed class LiveTvSchemaTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed record Graph(
        Guid OwnerId,
        Guid MemberId,
        Guid DeviceId,
        Guid LibraryId,
        Guid ClipLibraryId,
        Guid MovieId,
        Guid MovieVersionId,
        Guid MovieFileId,
        Guid OtherMovieId,
        Guid PlaylistId,
        Guid ChannelId,
        Guid BlockId,
        Guid ItemEntryId,
        Guid PlaylistEntryId,
        Guid PresetId,
        long OtherProgramId,
        Guid SessionId);

    private static async Task<(TestDatabase Db, SnugshelfDbContextFactory Contexts)> MigratedAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = db.CreateContexts();
        await new DatabaseMigrator(contexts, TimeProvider.System).MigrateAsync(Ct);
        return (db, contexts);
    }

    private static User NewUser(string name) => new() { Name = name, NameKey = name.ToUpperInvariant(), CreatedAt = T0 };

    private static Item NewMovie(Guid libraryId, string title) => new()
    {
        LibraryId = libraryId, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = T0, CreatedAt = T0, UpdatedAt = T0,
    };

    private static Channel NewChannel(Guid ownerId, int number) => new()
    {
        Number = number,
        Name = $"Channel {number}",
        OwnerUserId = ownerId,
        Visibility = ChannelVisibility.AllUsers,
        Playback = ChannelPlayback.Default,
        Seed = 42,
        Epoch = T0,
        TimeZone = "Europe/Berlin",
        ProfileKey = "1080p",
        CreatedAt = T0,
        UpdatedAt = T0,
    };

    private static PlaybackSession NewSession(Guid userId, Guid deviceId, Guid itemId, Guid versionId, PlaybackSessionRole role,
        Guid? channelId = null, DateTimeOffset? endedAt = null) => new()
    {
        UserId = userId,
        DeviceId = deviceId,
        ItemId = itemId,
        MediaVersionId = versionId,
        Mode = role == PlaybackSessionRole.Live ? PlaybackMode.Live : PlaybackMode.DirectPlay,
        Role = role,
        ChannelId = channelId,
        StartedAt = T0,
        LastStreamedAt = T0,
        EndedAt = endedAt,
        EndReason = endedAt is null ? null : SessionEndReason.Advanced,
    };

    /// <summary>A full channel graph: members, libraries, blocks, entries, positions, fillers, programs, chapters, clip tags and a session.</summary>
    private static async Task<Graph> SeedAsync(SnugshelfDbContextFactory contexts)
    {
        await using var db = contexts.CreateDbContext();
        var owner = NewUser("owner");
        var member = NewUser("member");
        db.Users.AddRange(owner, member);
        var device = new Device { UserId = owner.Id, Name = "TV", Platform = "web", CreatedAt = T0, LastSeenAt = T0 };
        db.Devices.Add(device);
        var library = new Library { Name = "Movies", Type = "movies", CreatedAt = T0 };
        var clipLibrary = new Library { Name = "Clips", Type = "clips", CreatedAt = T0 };
        db.Libraries.AddRange(library, clipLibrary);
        var movie = NewMovie(library.Id, "Movie");
        var other = NewMovie(library.Id, "Other");
        var clip = new Item { LibraryId = library.Id, Kind = VideoKinds.Clip, Title = "Ident", SortTitle = "Ident", AddedAt = T0, CreatedAt = T0, UpdatedAt = T0 };
        db.Items.AddRange(movie, other, clip);
        var version = new MediaVersion { ItemId = movie.Id };
        var otherVersion = new MediaVersion { ItemId = other.Id };
        db.MediaVersions.AddRange(version, otherVersion);
        var file = new MediaFile { MediaVersionId = version.Id, Path = "/media/movie.mkv", MTime = T0 };
        db.MediaFiles.Add(file);
        db.MediaChapters.AddRange(
            new MediaChapter { MediaFileId = file.Id, Index = 0, StartTicks = 0, EndTicks = 6_000_000_000, Title = "Opening" },
            new MediaChapter { MediaFileId = file.Id, Index = 1, StartTicks = 6_000_000_000, EndTicks = 12_000_000_000 });
        db.ClipTags.Add(new ClipTag { ItemId = clip.Id, Tag = "ident", Source = ClipTagSource.Folder });
        var playlist = new Playlist { UserId = owner.Id, Name = "Mine", CreatedAt = T0, UpdatedAt = T0 };
        db.Playlists.Add(playlist);

        var channel = NewChannel(owner.Id, 1);
        db.Channels.Add(channel);
        db.ChannelMembers.Add(new ChannelMember { ChannelId = channel.Id, UserId = member.Id });
        db.ChannelLibraries.AddRange(
            new ChannelLibrary { ChannelId = channel.Id, LibraryId = library.Id },
            new ChannelLibrary { ChannelId = channel.Id, LibraryId = clipLibrary.Id, IsClipLibrary = true });
        var block = new ScheduleBlock
        {
            ChannelId = channel.Id, Index = 0, Days = WeekDays.Saturday | WeekDays.Sunday, StartLocal = new TimeOnly(20, 15), Name = "Evening",
        };
        db.ScheduleBlocks.Add(block);
        var itemEntry = new ScheduleEntry
        {
            BlockId = block.Id, Index = 0, SourceKind = ScheduleSourceKind.Movie, SourceItemId = movie.Id, Order = ScheduleOrder.Random,
            PlayMode = SchedulePlayMode.Count, Count = 2, FixedStartLocal = new TimeOnly(21, 0), MinRepeatDistance = 3,
        };
        var playlistEntry = new ScheduleEntry
        {
            BlockId = block.Id, Index = 1, SourceKind = ScheduleSourceKind.Playlist, SourcePlaylistId = playlist.Id,
            Order = ScheduleOrder.Chronological, PlayMode = SchedulePlayMode.Flood,
        };
        db.ScheduleEntries.AddRange(itemEntry, playlistEntry);
        db.SourcePositions.AddRange(
            new SourcePosition { EntryId = itemEntry.Id, Round = 1, Index = 0, RoundSeed = 7, RoundStartedAt = T0, UpdatedAt = T0 },
            new SourcePosition { EntryId = playlistEntry.Id, Round = 0, Index = 2, RoundSeed = 9, RoundStartedAt = T0, UpdatedAt = T0 });
        var preset = new FillerPreset
        {
            OwnerUserId = owner.Id, Name = "Idents", Role = FillerRole.Ident, Condition = FillerCondition.Always, ClipCount = 1,
            Order = FillerOrder.Shuffle, ClipLibraryId = clipLibrary.Id, ClipTag = "ident", CreatedAt = T0, UpdatedAt = T0,
        };
        db.FillerPresets.Add(preset);
        db.ChannelFillers.AddRange(
            new ChannelFiller { ChannelId = channel.Id, Role = FillerRole.Ident, FillerPresetId = preset.Id },
            new ChannelFiller { ChannelId = channel.Id, Role = FillerRole.Ident, FillerPresetId = preset.Id, BlockId = block.Id });
        var program = new ChannelProgram
        {
            ChannelId = channel.Id, StartsAt = T0, EndsAt = T0.AddHours(2), ItemId = movie.Id, MediaVersionId = version.Id,
            OutPointTicks = 72_000_000_000, Role = ProgramRole.Content, EntryId = itemEntry.Id, GroupId = 1, Title = "Movie",
        };
        var otherProgram = new ChannelProgram
        {
            ChannelId = channel.Id, StartsAt = T0.AddHours(2), EndsAt = T0.AddHours(4), ItemId = other.Id, MediaVersionId = otherVersion.Id,
            OutPointTicks = 72_000_000_000, Role = ProgramRole.Content, GroupId = 2, Title = "Other",
        };
        db.ChannelPrograms.AddRange(program, otherProgram);
        var session = NewSession(owner.Id, device.Id, movie.Id, version.Id, PlaybackSessionRole.Live, channel.Id);
        db.PlaybackSessions.Add(session);
        await db.SaveChangesAsync(Ct);

        return new Graph(owner.Id, member.Id, device.Id, library.Id, clipLibrary.Id, movie.Id, version.Id, file.Id, other.Id, playlist.Id,
            channel.Id, block.Id, itemEntry.Id, playlistEntry.Id, preset.Id, otherProgram.Id, session.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_schedule_block_cascades_its_entries_positions_and_fillers(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);

        await using (var db = contexts.CreateDbContext())
            await db.ScheduleBlocks.Where(b => b.Id == g.BlockId).ExecuteDeleteAsync(Ct);

        await using var check = contexts.CreateDbContext();
        Assert.Equal(0, await check.ScheduleEntries.CountAsync(Ct));
        Assert.Equal(0, await check.SourcePositions.CountAsync(Ct));
        var filler = await check.ChannelFillers.SingleAsync(Ct);
        Assert.Null(filler.BlockId);
        Assert.Equal(2, await check.ChannelPrograms.CountAsync(Ct));
        Assert.All(await check.ChannelPrograms.ToListAsync(Ct), p => Assert.Null(p.EntryId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_channel_cascades_its_rows_and_detaches_its_sessions(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);

        await using (var db = contexts.CreateDbContext())
            await db.Channels.Where(c => c.Id == g.ChannelId).ExecuteDeleteAsync(Ct);

        await using var check = contexts.CreateDbContext();
        Assert.Equal(0, await check.ChannelMembers.CountAsync(Ct));
        Assert.Equal(0, await check.ChannelLibraries.CountAsync(Ct));
        Assert.Equal(0, await check.ScheduleBlocks.CountAsync(Ct));
        Assert.Equal(0, await check.ScheduleEntries.CountAsync(Ct));
        Assert.Equal(0, await check.SourcePositions.CountAsync(Ct));
        Assert.Equal(0, await check.ChannelFillers.CountAsync(Ct));
        Assert.Equal(0, await check.ChannelPrograms.CountAsync(Ct));
        var session = await check.PlaybackSessions.SingleAsync(s => s.Id == g.SessionId, Ct);
        Assert.Null(session.ChannelId);
        Assert.Equal(PlaybackSessionRole.Live, session.Role);
        Assert.Equal(1, await check.FillerPresets.CountAsync(Ct));
        Assert.Equal(2, await check.Users.CountAsync(u => u.Id == g.OwnerId || u.Id == g.MemberId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_an_item_used_by_a_schedule_entry_fails(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);
        await using (var db = contexts.CreateDbContext())
        {
            await db.PlaybackSessions.ExecuteDeleteAsync(Ct);
            await db.ChannelPrograms.ExecuteDeleteAsync(Ct);
        }

        await using var write = contexts.CreateDbContext();
        await Assert.ThrowsAnyAsync<DbException>(() => write.Items.Where(i => i.Id == g.MovieId).ExecuteDeleteAsync(Ct));

        await using var check = contexts.CreateDbContext();
        Assert.True(await check.Items.AnyAsync(i => i.Id == g.MovieId, Ct));
        Assert.Equal(g.MovieId, (await check.ScheduleEntries.SingleAsync(e => e.Id == g.ItemEntryId, Ct)).SourceItemId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_an_item_detaches_its_programs(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);

        await using (var db = contexts.CreateDbContext())
            await db.Items.Where(i => i.Id == g.OtherMovieId).ExecuteDeleteAsync(Ct);

        await using var check = contexts.CreateDbContext();
        var detached = await check.ChannelPrograms.SingleAsync(p => p.Id == g.OtherProgramId, Ct);
        Assert.Null(detached.ItemId);
        Assert.Null(detached.MediaVersionId);
        Assert.Equal("Other", detached.Title);
        var kept = await check.ChannelPrograms.SingleAsync(p => p.Id != g.OtherProgramId, Ct);
        Assert.Equal(g.MovieId, kept.ItemId);
        Assert.Equal(g.MovieVersionId, kept.MediaVersionId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_media_file_cascades_its_chapters(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);
        await using (var read = contexts.CreateDbContext())
            Assert.Equal([0, 1], await read.MediaChapters.Where(c => c.MediaFileId == g.MovieFileId).OrderBy(c => c.Index).Select(c => c.Index).ToListAsync(Ct));

        await using (var db = contexts.CreateDbContext())
            await db.MediaFiles.Where(f => f.Id == g.MovieFileId).ExecuteDeleteAsync(Ct);

        await using var check = contexts.CreateDbContext();
        Assert.Equal(0, await check.MediaChapters.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_clip_library_cascades_presets_their_fillers_and_channel_libraries(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);

        await using (var db = contexts.CreateDbContext())
            await db.Libraries.Where(l => l.Id == g.ClipLibraryId).ExecuteDeleteAsync(Ct);

        await using var check = contexts.CreateDbContext();
        Assert.Equal(0, await check.FillerPresets.CountAsync(Ct));
        Assert.Equal(0, await check.ChannelFillers.CountAsync(Ct));
        var remaining = await check.ChannelLibraries.SingleAsync(Ct);
        Assert.Equal(g.LibraryId, remaining.LibraryId);
        Assert.True(await check.Channels.AnyAsync(c => c.Id == g.ChannelId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_playlist_cascades_its_schedule_entries(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);

        await using (var db = contexts.CreateDbContext())
            await db.Playlists.Where(p => p.Id == g.PlaylistId).ExecuteDeleteAsync(Ct);

        await using var check = contexts.CreateDbContext();
        var entry = await check.ScheduleEntries.SingleAsync(Ct);
        Assert.Equal(g.ItemEntryId, entry.Id);
        Assert.Equal(g.ItemEntryId, (await check.SourcePositions.SingleAsync(Ct)).EntryId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_an_owner_with_a_channel_or_preset_fails(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);
        await using (var db = contexts.CreateDbContext())
        {
            await db.PlaybackSessions.ExecuteDeleteAsync(Ct);
            await db.Devices.ExecuteDeleteAsync(Ct);
            await db.Playlists.ExecuteDeleteAsync(Ct);
        }

        await using (var write = contexts.CreateDbContext())
            await Assert.ThrowsAnyAsync<DbException>(() => write.Users.Where(u => u.Id == g.OwnerId).ExecuteDeleteAsync(Ct));
        await using (var db = contexts.CreateDbContext())
            await db.Channels.ExecuteDeleteAsync(Ct);
        await using (var write = contexts.CreateDbContext())
            await Assert.ThrowsAnyAsync<DbException>(() => write.Users.Where(u => u.Id == g.OwnerId).ExecuteDeleteAsync(Ct));

        await using var check = contexts.CreateDbContext();
        Assert.True(await check.Users.AnyAsync(u => u.Id == g.OwnerId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_member_removes_the_membership(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);

        await using (var db = contexts.CreateDbContext())
            await db.Users.Where(u => u.Id == g.MemberId).ExecuteDeleteAsync(Ct);

        await using var check = contexts.CreateDbContext();
        Assert.Equal(0, await check.ChannelMembers.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Channel_numbers_are_unique(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);

        await using (var ok = contexts.CreateDbContext())
        {
            ok.Channels.Add(NewChannel(g.OwnerId, 2));
            await ok.SaveChangesAsync(Ct);
        }

        await using var db = contexts.CreateDbContext();
        db.Channels.Add(NewChannel(g.OwnerId, 1));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Program_start_is_unique_per_channel(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);
        var otherChannel = NewChannel(g.OwnerId, 2);
        await using (var ok = contexts.CreateDbContext())
        {
            ok.Channels.Add(otherChannel);
            ok.ChannelPrograms.Add(new ChannelProgram
            {
                ChannelId = otherChannel.Id, StartsAt = T0, EndsAt = T0.AddMinutes(1), Role = ProgramRole.Fallback, GroupId = 1, Title = "Fallback",
            });
            await ok.SaveChangesAsync(Ct);
        }

        await using var db = contexts.CreateDbContext();
        db.ChannelPrograms.Add(new ChannelProgram
        {
            ChannelId = g.ChannelId, StartsAt = T0, EndsAt = T0.AddMinutes(1), Role = ProgramRole.Ident, GroupId = 1, Title = "Ident",
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Program_ids_are_ascending_identities(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);

        await using var db = contexts.CreateDbContext();
        var next = new ChannelProgram
        {
            ChannelId = g.ChannelId, StartsAt = T0.AddHours(4), EndsAt = T0.AddHours(5), Role = ProgramRole.Fallback, GroupId = 3, Title = "Fallback",
        };
        db.ChannelPrograms.Add(next);
        await db.SaveChangesAsync(Ct);

        Assert.True(next.Id > g.OtherProgramId, $"{next.Id} after {g.OtherProgramId}");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Channel_wide_filler_is_unique_per_role(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);

        await using (var ok = contexts.CreateDbContext())
        {
            ok.ChannelFillers.Add(new ChannelFiller { ChannelId = g.ChannelId, Role = FillerRole.PreRoll, FillerPresetId = g.PresetId });
            await ok.SaveChangesAsync(Ct);
        }

        await using var db = contexts.CreateDbContext();
        db.ChannelFillers.Add(new ChannelFiller { ChannelId = g.ChannelId, Role = FillerRole.Ident, FillerPresetId = g.PresetId });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Block_filler_is_unique_per_role_and_block(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);
        var secondBlock = new ScheduleBlock { ChannelId = g.ChannelId, Index = 1, Days = WeekDays.Monday, StartLocal = new TimeOnly(6, 0) };

        await using (var ok = contexts.CreateDbContext())
        {
            ok.ScheduleBlocks.Add(secondBlock);
            ok.ChannelFillers.Add(new ChannelFiller { ChannelId = g.ChannelId, Role = FillerRole.Ident, FillerPresetId = g.PresetId, BlockId = secondBlock.Id });
            await ok.SaveChangesAsync(Ct);
        }

        await using var db = contexts.CreateDbContext();
        db.ChannelFillers.Add(new ChannelFiller { ChannelId = g.ChannelId, Role = FillerRole.Ident, FillerPresetId = g.PresetId, BlockId = g.BlockId });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Block_index_and_entry_index_are_unique(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);

        await using (var blocks = contexts.CreateDbContext())
        {
            blocks.ScheduleBlocks.Add(new ScheduleBlock { ChannelId = g.ChannelId, Index = 0, Days = WeekDays.Monday, StartLocal = new TimeOnly(6, 0) });
            await Assert.ThrowsAsync<DbUpdateException>(() => blocks.SaveChangesAsync(Ct));
        }

        await using var entries = contexts.CreateDbContext();
        entries.ScheduleEntries.Add(new ScheduleEntry
        {
            BlockId = g.BlockId, Index = 1, SourceKind = ScheduleSourceKind.Movie, SourceItemId = g.OtherMovieId,
            Order = ScheduleOrder.Shuffle, PlayMode = SchedulePlayMode.One,
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => entries.SaveChangesAsync(Ct));
    }

    public static TheoryData<DatabaseKind, PlaybackSessionRole, PlaybackSessionRole, bool, bool> DeviceCases()
    {
        var data = new TheoryData<DatabaseKind, PlaybackSessionRole, PlaybackSessionRole, bool, bool>();
        foreach (var kind in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
        {
            data.Add(kind, PlaybackSessionRole.Normal, PlaybackSessionRole.Normal, false, false);
            data.Add(kind, PlaybackSessionRole.Normal, PlaybackSessionRole.Live, false, false);
            data.Add(kind, PlaybackSessionRole.Live, PlaybackSessionRole.Live, false, false);
            data.Add(kind, PlaybackSessionRole.Preloaded, PlaybackSessionRole.Preloaded, false, false);
            data.Add(kind, PlaybackSessionRole.Preloaded, PlaybackSessionRole.Preloaded, true, true);
            data.Add(kind, PlaybackSessionRole.Normal, PlaybackSessionRole.Normal, true, true);
            data.Add(kind, PlaybackSessionRole.Normal, PlaybackSessionRole.Preloaded, false, true);
            data.Add(kind, PlaybackSessionRole.Live, PlaybackSessionRole.Preloaded, false, true);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(DeviceCases))]
    public async Task Open_sessions_per_device_follow_the_role_indexes(DatabaseKind kind, PlaybackSessionRole first, PlaybackSessionRole second,
        bool firstEnded, bool allowed)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);
        var device = new Device { UserId = g.OwnerId, Name = "Phone", Platform = "ios", CreatedAt = T0, LastSeenAt = T0 };
        await using (var setup = contexts.CreateDbContext())
        {
            setup.Devices.Add(device);
            setup.PlaybackSessions.Add(NewSession(g.OwnerId, device.Id, g.MovieId, g.MovieVersionId, first, endedAt: firstEnded ? T0 : null));
            await setup.SaveChangesAsync(Ct);
        }

        await using var db = contexts.CreateDbContext();
        db.PlaybackSessions.Add(NewSession(g.OwnerId, device.Id, g.MovieId, g.MovieVersionId, second));
        if (allowed)
        {
            await db.SaveChangesAsync(Ct);
            await using var check = contexts.CreateDbContext();
            Assert.Equal(2, await check.PlaybackSessions.CountAsync(s => s.DeviceId == device.Id, Ct));
        }
        else
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Channel_version_rises_on_save_and_schedule_version_does_not(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);

        await using (var db = contexts.CreateDbContext())
        {
            var channel = await db.Channels.SingleAsync(c => c.Id == g.ChannelId, Ct);
            Assert.Equal((0L, 0L), (channel.Version, channel.ScheduleVersion));
            channel.Name = "Renamed";
            await db.SaveChangesAsync(Ct);
        }

        await using (var stale = contexts.CreateDbContext())
        {
            var preset = await stale.FillerPresets.SingleAsync(p => p.Id == g.PresetId, Ct);
            preset.Name = "Renamed";
            await stale.SaveChangesAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        var stored = await check.Channels.SingleAsync(c => c.Id == g.ChannelId, Ct);
        Assert.Equal(("Renamed", 1L, 0L), (stored.Name, stored.Version, stored.ScheduleVersion));
        Assert.Equal(1L, (await check.FillerPresets.SingleAsync(p => p.Id == g.PresetId, Ct)).Version);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Stale_channel_write_fails(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var g = await SeedAsync(contexts);
        await using var first = contexts.CreateDbContext();
        await using var second = contexts.CreateDbContext();
        var a = await first.Channels.SingleAsync(c => c.Id == g.ChannelId, Ct);
        var b = await second.Channels.SingleAsync(c => c.Id == g.ChannelId, Ct);

        a.Name = "First";
        await first.SaveChangesAsync(Ct);
        b.Name = "Second";

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Server_settings_and_users_get_the_live_tv_defaults(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;

        await using var db = contexts.CreateDbContext();
        var settings = await db.ServerSettings.SingleAsync(Ct);
        Assert.Equal((LiveTvCreators.Admins, LiveTvPlayback.ClientStitching), (settings.LiveTvCreators, settings.LiveTvDefaultPlayback));
        Assert.False((await db.Users.SingleAsync(u => u.Id == SystemUsers.DeletedId, Ct)).CanCreateChannels);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_session_from_before_the_migration_reads_role_normal(DatabaseKind kind)
    {
        // Empty: migrates to the migration before AddLiveTv first.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var device = new Device { UserId = SystemUsers.DeletedId, Name = "TV", Platform = "web", CreatedAt = T0, LastSeenAt = T0 };
        var library = new Library { Name = "Movies", Type = "movies", CreatedAt = T0 };
        var movie = NewMovie(library.Id, "Movie");
        var version = new MediaVersion { ItemId = movie.Id };
        var sessionId = Guid.CreateVersion7();
        await using (var db = contexts.CreateDbContext())
        {
            var migrations = db.Database.GetMigrations().ToList();
            var before = migrations[migrations.FindIndex(m => m.EndsWith("_AddLiveTv", StringComparison.Ordinal)) - 1];
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);

            // Tables no later migration changed go through the model; Item and the session row need the old column set.
            db.Devices.Add(device);
            db.Libraries.Add(library);
            await db.SaveChangesAsync(Ct);
            await OldSchemaRows.InsertAsync(db, kind, [movie], Ct);
            db.MediaVersions.Add(version);
            await db.SaveChangesAsync(Ct);

            var session = db.Model.FindEntityType(typeof(PlaybackSession))!;
            object? Stored(string property, object value) =>
                session.FindProperty(property)!.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(value) : value;
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO "PlaybackSession" ("Id", "UserId", "DeviceId", "ItemId", "MediaVersionId", "Mode", "IsRemote", "PositionTicks",
                    "StartedAt", "LastStreamedAt", "Version")
                VALUES ({0}, {1}, {2}, {3}, {4}, {5}, {6}, {7}, {8}, {9}, {10})
                """,
                [sessionId, SystemUsers.DeletedId, device.Id, movie.Id, version.Id, "DirectPlay", false, 0L,
                    Stored(nameof(PlaybackSession.StartedAt), T0)!, Stored(nameof(PlaybackSession.LastStreamedAt), T0)!, 0L],
                Ct);

            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        }

        await using var check = contexts.CreateDbContext();
        var stored = await check.PlaybackSessions.SingleAsync(s => s.Id == sessionId, Ct);
        Assert.Equal(PlaybackSessionRole.Normal, stored.Role);
        Assert.Null(stored.ChannelId);
        Assert.Null(stored.ViewerId);
        Assert.Equal(T0, stored.StartedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_source_position_from_before_the_migration_starts_its_round_at_its_update_time(DatabaseKind kind)
    {
        // Empty: migrates to the migration before AddSourcePositionRoundStart first.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var updatedAt = T0.AddHours(5);
        var channel = NewChannel(SystemUsers.DeletedId, 1);
        var block = new ScheduleBlock { ChannelId = channel.Id, Index = 0, Days = WeekDays.Monday, StartLocal = new TimeOnly(20, 0) };
        var entry = new ScheduleEntry
        {
            BlockId = block.Id, Index = 0, SourceKind = ScheduleSourceKind.Playlist, Order = ScheduleOrder.Chronological,
            PlayMode = SchedulePlayMode.Flood,
        };
        var playlist = new Playlist { UserId = SystemUsers.DeletedId, Name = "Mine", CreatedAt = T0, UpdatedAt = T0 };
        entry.SourcePlaylistId = playlist.Id;
        await using (var db = contexts.CreateDbContext())
        {
            var migrations = db.Database.GetMigrations().ToList();
            var before = migrations[migrations.FindIndex(m => m.EndsWith("_AddSourcePositionRoundStart", StringComparison.Ordinal)) - 1];
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);

            // Tables the migration does not change go through the model; the position row and the playlist (later
            // migrations add columns to it) need the old column set.
            object Stored<T>(string property, object value) =>
                db.Model.FindEntityType(typeof(T))!.FindProperty(property)!.GetTypeMapping().Converter is { } c ? c.ConvertToProvider(value)! : value;
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO "Playlist" ("Id", "UserId", "Name", "CreatedAt", "UpdatedAt", "Version")
                VALUES ({0}, {1}, {2}, {3}, {4}, {5})
                """,
                [Stored<Playlist>(nameof(Playlist.Id), playlist.Id), Stored<Playlist>(nameof(Playlist.UserId), playlist.UserId), playlist.Name,
                    Stored<Playlist>(nameof(Playlist.CreatedAt), playlist.CreatedAt), Stored<Playlist>(nameof(Playlist.UpdatedAt), playlist.UpdatedAt), 0L],
                Ct);
            db.Channels.Add(channel);
            db.ScheduleBlocks.Add(block);
            db.ScheduleEntries.Add(entry);
            await db.SaveChangesAsync(Ct);

            var converter = db.Model.FindEntityType(typeof(SourcePosition))!.FindProperty(nameof(SourcePosition.UpdatedAt))!
                .GetTypeMapping().Converter;
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO "SourcePosition" ("EntryId", "Round", "Index", "RoundSeed", "UpdatedAt")
                VALUES ({0}, {1}, {2}, {3}, {4})
                """,
                [entry.Id, 3, 7, 11L, converter is null ? updatedAt : converter.ConvertToProvider(updatedAt)!],
                Ct);

            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        }

        await using var check = contexts.CreateDbContext();
        var stored = await check.SourcePositions.SingleAsync(p => p.EntryId == entry.Id, Ct);
        Assert.Equal(updatedAt, stored.RoundStartedAt);
        Assert.Equal((3, 7, 11L, updatedAt), (stored.Round, stored.Index, stored.RoundSeed, stored.UpdatedAt));
    }
}

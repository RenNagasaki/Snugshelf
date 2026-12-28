using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Scanning;

/// <summary>Mehrteilige Filme (D88): Teile einer Version, Laufzeit als Summe, Zusammenführen des Bestands vor D88.</summary>
public sealed class PartScanTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Laufzeit je Datei aus dem <see cref="FakeProbe"/>.</summary>
    private static readonly TimeSpan PartRuntime = TimeSpan.FromMinutes(42);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Parts_of_a_movie_become_one_version_and_later_parts_join_it(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        ScanHarness.Write(root, "Inception (2010)/Inception (2010) - cd1.mkv");
        ScanHarness.Write(root, "Inception (2010)/Inception (2010) - cd2.mkv");
        ScanHarness.Write(root, "Inception (2010)/Inception (2010) - 4K.mkv");
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);

        await h.ScanAsync(library.Id);

        await using (var db = await h.ContextAsync())
        {
            var movie = await db.Items.SingleAsync(i => i.LibraryId == library.Id, Ct);
            var versions = await db.MediaVersions.Include(v => v.Files).Where(v => v.ItemId == movie.Id).ToListAsync(Ct);
            Assert.Equal(2, versions.Count);
            var stacked = versions.Single(v => v.Files.Count == 2);
            Assert.Null(stacked.Name);
            Assert.Equal([1, 2], stacked.Files.OrderBy(f => f.PartNumber).Select(f => f.PartNumber ?? 0));
            Assert.All(stacked.Files, f => Assert.Equal(PartRuntime, f.Runtime));
            Assert.Equal(2 * PartRuntime, stacked.Runtime);
            var single = versions.Single(v => v.Files.Count == 1);
            Assert.Equal("4K", single.Name);
            Assert.Null(single.Files[0].PartNumber);
            Assert.Equal(PartRuntime, single.Runtime);
        }

        ScanHarness.Write(root, "Inception (2010)/Inception (2010) - cd3.mkv");
        await h.ScanAsync(library.Id);

        await using (var db = await h.ContextAsync())
        {
            var versions = await db.MediaVersions.Include(v => v.Files).Where(v => v.RemovedAt == null).ToListAsync(Ct);
            Assert.Equal(2, versions.Count);
            var stacked = versions.Single(v => v.Files.Count > 1);
            Assert.Equal([1, 2, 3], stacked.Files.OrderBy(f => f.PartNumber).Select(f => f.PartNumber ?? 0));
            Assert.Equal(3 * PartRuntime, stacked.Runtime);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Versions_from_before_parts_are_joined_and_leave_tombstones_and_end_open_sessions(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        ScanHarness.Write(root, "Heat (1995)/Heat (1995) - cd1.mkv");
        ScanHarness.Write(root, "Heat (1995)/Heat (1995) - cd2.mkv");
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);
        await h.ScanAsync(library.Id);

        // Stand vor D88 herstellen: je Datei eine Version, Name aus dem Dateinamen, keine Teilnummer, keine Laufzeit je Datei.
        Guid first, second, openSession, closedSession;
        await using (var db = await h.ContextAsync())
        {
            var version = await db.MediaVersions.Include(v => v.Files).SingleAsync(Ct);
            var cd2 = version.Files.Single(f => f.PartNumber == 2);
            var old = new MediaVersion { ItemId = version.ItemId, Name = "cd2", Container = "mkv", Bitrate = 9_000_000, Runtime = PartRuntime };
            db.MediaVersions.Add(old);
            cd2.MediaVersionId = old.Id;
            foreach (var file in version.Files.Append(cd2))
                (file.PartNumber, file.Runtime) = (null, null);
            version.Name = "cd1";
            version.Runtime = PartRuntime;

            var user = new User { Name = "viewer", NameKey = User.NormalizeName("viewer"), Role = UserRole.User, CreatedAt = ScanHarness.Start };
            db.Users.Add(user);
            var device = new Device { UserId = user.Id, Name = "Browser", Platform = "web", CreatedAt = ScanHarness.Start, LastSeenAt = ScanHarness.Start };
            db.Devices.Add(device);
            var closed = Session(user.Id, device.Id, version.ItemId, old.Id, endedAt: ScanHarness.Start);
            var open = Session(user.Id, device.Id, version.ItemId, old.Id, endedAt: null);
            db.PlaybackSessions.AddRange(closed, open);
            await db.SaveChangesAsync(Ct);
            (first, second, openSession, closedSession) = (version.Id, old.Id, open.Id, closed.Id);
        }

        var summary = await h.ScanAsync(library.Id);

        Assert.Equal(1, summary.PartsJoined);
        await using (var db = await h.ContextAsync())
        {
            var target = await db.MediaVersions.Include(v => v.Files).SingleAsync(v => v.Id == first, Ct);
            Assert.Null(target.RemovedAt);
            Assert.Null(target.Name);
            Assert.Equal([1, 2], target.Files.OrderBy(f => f.PartNumber).Select(f => f.PartNumber ?? 0));
            Assert.Equal(2 * PartRuntime, target.Runtime);
            Assert.Equal(9_000_000, target.Bitrate);

            var tombstone = await db.MediaVersions.Include(v => v.Files).SingleAsync(v => v.Id == second, Ct);
            Assert.NotNull(tombstone.RemovedAt);
            Assert.Empty(tombstone.Files);

            var sessions = await db.PlaybackSessions.ToDictionaryAsync(s => s.Id, Ct);
            Assert.Equal(second, sessions[closedSession].MediaVersionId);
            Assert.Equal(SessionEndReason.Stopped, sessions[closedSession].EndReason);
            Assert.NotNull(sessions[openSession].EndedAt);
            Assert.Equal(SessionEndReason.Revoked, sessions[openSession].EndReason);
        }

        // Ein weiterer Lauf ändert nichts mehr.
        Assert.Equal(0, (await h.ScanAsync(library.Id)).PartsJoined);
    }

    private static PlaybackSession Session(Guid userId, Guid deviceId, Guid itemId, Guid versionId, DateTimeOffset? endedAt) => new()
    {
        UserId = userId,
        DeviceId = deviceId,
        ItemId = itemId,
        MediaVersionId = versionId,
        Mode = PlaybackMode.DirectPlay,
        StartedAt = ScanHarness.Start,
        LastStreamedAt = ScanHarness.Start,
        EndedAt = endedAt,
        EndReason = endedAt is null ? null : SessionEndReason.Stopped,
    };
}

using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Playback.Direct;

/// <summary>Läuft allein: <c>GC.GetTotalMemory</c> misst den ganzen Prozess, parallele Tests zählten sonst als Zuwachs mit.</summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class ProcessMemoryCollection;

/// <summary>Plan <c>m3-direct</c>: eine Datei über 1 GB (sparse) streamt in Teilen ohne Speicherwachstum.</summary>
[Collection(typeof(ProcessMemoryCollection))]
public sealed class DirectPlayMemoryTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_file_over_one_gigabyte_streams_in_parts_without_memory_growth()
    {
        var (host, admin) = await PlaybackHarness.StartAsync(DatabaseKind.Sqlite, postgres, Ct);
        await using var _ = host;
        var (libraryId, folder) = await PlaybackHarness.AddMovieLibraryAsync(host, admin, Ct);
        var path = Path.Combine(folder, "big.mp4");
        const long size = (1L << 30) + 12_345;
        await using (var sparse = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        {
            sparse.SetLength(size);
            sparse.Position = size - 4;
            await sparse.WriteAsync("tail"u8.ToArray(), Ct);
        }
        var itemId = await AddRowsAsync(host, libraryId, path, size);
        var decided = await PlaybackHarness.DecideAsync(host, admin, itemId, Ct, profile: Profiles.Browser);
        Assert.Equal(PlaybackMode.DirectPlay, decided.Mode);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        const long part = 128L << 20;
        var buffer = new byte[1 << 16];
        long total = 0;
        byte[] last = [];
        for (long offset = 0; offset < size; offset += part)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/" + decided.StreamUrl);
            request.Headers.Range = new RangeHeaderValue(offset, Math.Min(offset + part, size) - 1);
            using var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
            Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
            await using var body = await response.Content.ReadAsStreamAsync(Ct);
            int read;
            while ((read = await body.ReadAsync(buffer, Ct)) > 0)
            {
                total += read;
                if (total == size)
                    last = buffer[(read - 4)..read];
            }
            var grown = GC.GetTotalMemory(forceFullCollection: false) - baseline;
            Assert.True(grown < 256L << 20, $"Memory grew by {grown >> 20} MB after {total >> 20} MB.");
        }
        Assert.Equal(size, total);
        Assert.Equal("tail"u8.ToArray(), last);
        var after = GC.GetTotalMemory(forceFullCollection: true) - baseline;
        Assert.True(after < 64L << 20, $"Memory grew by {after >> 20} MB.");
    }

    private static async Task<Guid> AddRowsAsync(AuthHost host, Guid libraryId, string path, long size)
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = await host.DbAsync(Ct);
        var folderId = await db.LibraryFolders.Where(f => f.LibraryId == libraryId).Select(f => f.Id).SingleAsync(Ct);
        var item = new Item { LibraryId = libraryId, Kind = VideoKinds.Movie, Title = "Big", SortTitle = "Big", AddedAt = now, CreatedAt = now, UpdatedAt = now };
        var version = new MediaVersion { ItemId = item.Id, Container = "mp4", Height = 1080, VideoRange = "SDR" };
        var file = new MediaFile { MediaVersionId = version.Id, Path = path, MTime = now, Size = size, LibraryFolderId = folderId };
        db.AddRange(item, version, file,
            new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264", Profile = "High", BitDepth = 8 },
            new MediaStream { MediaFileId = file.Id, Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = "eng" });
        await db.SaveChangesAsync(Ct);
        return item.Id;
    }
}

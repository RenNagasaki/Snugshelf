using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Libraries;
using Snugshelf.Import;
using Snugshelf.Import.Sources;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import.Sources;

/// <summary>A YouTube library never receives imported history, like a clips library (Feedback I).</summary>
public sealed class YouTubeExclusionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_youtube_library_is_refused_as_mapping_target(DatabaseKind kind)
    {
        await using var h = await ImportHarness.StartAsync(kind, postgres);
        var youtube = await h.Host.ReadAsync<Snugshelf.Server.Libraries.LibraryView>(await h.Host.SendAsync(HttpMethod.Post, "/libraries",
            new { name = "YouTube", type = LibraryTypeNames.YouTube, folders = Array.Empty<string>() }), HttpStatusCode.Created);

        using var response = await h.Host.SendAsync(HttpMethod.Put, $"/import/sources/{h.SourceId}",
            new ImportSourceUpdate(Libraries: [new ImportSourceLibraryView("1", h.LibraryId), new ImportSourceLibraryView("2", youtube.Id)]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportSourceService.BadRequestCode, await Snugshelf.IntegrationTests.Metadata.ItemHost.CodeAsync(response));
        await using var db = await h.Host.ContextAsync();
        Assert.Equal([h.LibraryId], await db.ImportSourceLibraries.Where(l => l.ImportSourceId == h.SourceId).Select(l => l.LibraryId).ToListAsync(Ct));
    }
}

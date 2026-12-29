using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Import;
using Snugshelf.Import.Sources;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;
using static Snugshelf.IntegrationTests.Views.Enrichment.EnrichmentRequests;

namespace Snugshelf.IntegrationTests.Import.Sources;

/// <summary>
/// Only a library whose type has a listed kind receives imported history: YouTube, clips and a type not registered at
/// this start are refused with the same status and code. Only clips are named in the text.
/// </summary>
public sealed class YouTubeExclusionTests(PostgresFixture postgres)
{
    private const string English = "One of the chosen libraries cannot receive imported history. Choose another library.";
    private const string German = "Eine der gewählten Bibliotheken kann keine importierte Historie aufnehmen. Wähl eine andere Bibliothek.";
    private const string ClipsEnglish = "A clips library cannot receive imported history. Choose another library.";
    private const string ClipsGerman = "Eine Clip-Bibliothek kann keine importierte Historie aufnehmen. Wähl eine andere Bibliothek.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(DatabaseKind.Postgres, "youtube", English, German)]
    [InlineData(DatabaseKind.Sqlite, "youtube", English, German)]
    [InlineData(DatabaseKind.Postgres, "gone", English, German)]
    [InlineData(DatabaseKind.Sqlite, "gone", English, German)]
    [InlineData(DatabaseKind.Postgres, VideoTypeNames.Clips, ClipsEnglish, ClipsGerman)]
    [InlineData(DatabaseKind.Sqlite, VideoTypeNames.Clips, ClipsEnglish, ClipsGerman)]
    public async Task A_library_without_listed_titles_is_refused_as_mapping_target(DatabaseKind kind, string type, string english, string german)
    {
        await using var h = await ImportHarness.StartAsync(kind, postgres);
        var library = new Library { Name = "No history", Type = type, CreatedAt = ImportHarness.T0 };
        await using (var seed = await h.Host.ContextAsync())
        {
            seed.Libraries.Add(library);
            await seed.SaveChangesAsync(Ct);
        }

        foreach (var (language, text) in new[] { ("en", english), ("de", german) })
        {
            using var response = await SendAsync(h.Host.Client, HttpMethod.Put, $"/import/sources/{h.SourceId}", TestAuth.Admin(h.Host.AdminId), language: language,
                content: JsonContent.Create(new ImportSourceUpdate(Libraries: [new ImportSourceLibraryView("1", h.LibraryId), new ImportSourceLibraryView("2", library.Id)])));
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
            Assert.Equal((HttpStatusCode.BadRequest, ImportSourceService.BadRequestCode, text), (response.StatusCode, (string?)body["code"], (string?)body["detail"]));
        }

        await using var db = await h.Host.ContextAsync();
        Assert.Equal([h.LibraryId], await db.ImportSourceLibraries.Where(l => l.ImportSourceId == h.SourceId).Select(l => l.LibraryId).ToListAsync(Ct));
    }
}

using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>
/// A source item stored before the import vocabulary <c>ImportItemKind</c> (D165) keeps its <c>IdentityHash</c>: a manual
/// match is not "source changed" afterwards, and the API still answers <c>movie</c>.
/// </summary>
public sealed class StoredIdentityHashTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Written by the code before D165 for kind "Movie", tmdb 603 and the path below (library "1", no episode).
    private const string HashBeforeD165 = "5045e01f5447de9c7ae2526d04504cc2559df83fa0234a9a25d27c3757cfdaa0";

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_manual_match_stored_before_the_import_vocabulary_is_not_source_changed(DatabaseKind kind)
    {
        await using var h = await ImportHarness.StartAsync(kind, postgres);
        var item = await h.Host.AddItemAsync(h.LibraryId, VideoKinds.Movie, "Matrix");
        var row = h.SourceItem("m1", item.Id);
        row.MatchedBy = ImportMatchedBy.Manual;
        row.SourceExternalIds = """{"ids":{"tmdb":"603"},"episode":null}""";
        row.SourcePath = "/DATA/MATRIX.MKV";
        row.IdentityHash = HashBeforeD165;
        await using (var db = await h.Host.ContextAsync())
        {
            db.ImportSourceItems.Add(row);
            await db.SaveChangesAsync(Ct);
        }

        var response = await h.Host.SendAsync(HttpMethod.Get, $"/import/sources/{h.SourceId}/items?matchedBy=Manual");
        var page = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

        var view = Assert.Single(page["items"]!.AsArray())!;
        Assert.Equal(row.Id, view["id"]!.GetValue<Guid>());
        Assert.False(view["sourceChanged"]!.GetValue<bool>());
        Assert.Equal("movie", view["kind"]!.GetValue<string>());
        Assert.Equal(item.Id, view["itemId"]!.GetValue<Guid>());
    }
}

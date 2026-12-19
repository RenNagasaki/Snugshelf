using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Migrations;

/// <summary>
/// Requests of the old schema, migrated by <c>NeutralCoreTables</c> and served by a host on that database (work package
/// criterion 4, request part): overrides from <c>TargetSettings</c>, the chosen target, no fallback. Both providers.
/// </summary>
public sealed class NeutralCoreTablesRequestViewTests(PostgresFixture postgres)
{
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Carried_over_requests_answer_their_overrides_and_their_chosen_targets(DatabaseKind kind)
    {
        using var harness = await NeutralCoreTablesHarness.MigratedAsync(kind, postgres);
        await using var running = await harness.StartHostAsync();

        var sent = await running.ReadAsync<RequestView>(
            await running.SendAsync(HttpMethod.Get, $"/requests/{harness.OverridesRequestId}"), HttpStatusCode.OK);
        var plain = await running.ReadAsync<RequestView>(
            await running.SendAsync(HttpMethod.Get, $"/requests/{harness.PlainRequestId}"), HttpStatusCode.OK);

        Assert.Equal((9, "/movies4k", (Guid?)harness.RadarrTargetId, "Radarr HD", false, MediaRequestStatus.Sent, 2L),
            (sent.QualityProfileId!.Value, sent.RootFolderPath, sent.TargetId, sent.TargetName, sent.TargetFallback, sent.Status, sent.Version));
        Assert.Equal([3], sent.Tags);
        Assert.Equal(((int?)null, (string?)null, (Guid?)harness.SonarrStandardTargetId, "Sonarr HD", false, MediaRequestStatus.Pending),
            (plain.QualityProfileId, plain.RootFolderPath, plain.TargetId, plain.TargetName, plain.TargetFallback, plain.Status));
        Assert.Null(plain.Tags);
    }
}

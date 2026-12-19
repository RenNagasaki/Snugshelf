using Microsoft.Extensions.Configuration;
using Snugshelf.Data.History;
using Snugshelf.Import.Sources.Jobs;
using Snugshelf.Server.Database;

namespace Snugshelf.Server.Cli;

/// <summary>
/// <c>snugshelf db rebuild-playcounts</c> (D31, Plan <c>m35-sources</c>): baut <c>PlayCount</c>/<c>LastPlayedAt</c> aller
/// Items neu auf, nur bei gestopptem Server (Start-Lock wie <c>keys rotate</c>, läuft der Server → Exit 75; dort
/// <c>POST /api/v1/jobs</c> mit <c>rebuild-playcounts</c>). Dieselbe Logik wie der Job (<see cref="PlayCountRebuild"/>).
/// </summary>
public static class DbRebuildPlayCountsCommand
{
    public static Task<int> RunAsync(IConfiguration configuration, TextWriter output, TextWriter error, CancellationToken cancellationToken,
        Func<Snugshelf.Core.Configuration.DatabaseSettings, Snugshelf.Data.IDatabaseProvider>? providers = null) =>
        CliDatabase.RunAsync(configuration, DatabaseStartupMode.Command, takeLock: true, output, error, cancellationToken,
            async cli =>
            {
                var counters = await PlayCountRebuild.RunAsync(cli.Contexts, new PlayCountRebuilder(), null, cancellationToken).ConfigureAwait(false);
                await output.WriteLineAsync($"Play counts rebuilt for {counters["items-rebuilt"]} items in {counters["blocks"]} blocks.").ConfigureAwait(false);
                return Startup.ExitCodes.Ok;
            }, providers);
}

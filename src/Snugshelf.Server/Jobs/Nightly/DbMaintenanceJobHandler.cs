using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Data.Maintenance;

namespace Snugshelf.Server.Jobs.Nightly;

/// <summary>
/// Job <c>db-maintenance</c> (D57, D66 Punkt 8): letztes Glied der nächtlichen Kette, auch von Hand über <c>POST /jobs</c>.
/// Die Arbeit macht <see cref="IDatabaseMaintenance"/> aus <see cref="IDatabaseProvider.CreateMaintenance"/>, die Zähler
/// des Providers gehen nach <c>Job.Result</c>. Lehnt die DB ab → <c>Failed</c> mit <see cref="FailedCode"/>.
/// </summary>
public sealed partial class DbMaintenanceJobHandler(IDatabaseProvider provider, ILogger<DbMaintenanceJobHandler> logger) : IJobHandler
{
    public const string FailedCode = "db.maintenance_failed";

    public string Kind => JobKinds.DbMaintenance;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        IReadOnlyDictionary<string, long> counters;
        try
        {
            counters = await provider.CreateMaintenance().RunAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DatabaseMaintenanceException e)
        {
            LogFailed(logger, e, e.Message);
            throw new JobFailedException(FailedCode, e.Message);
        }
        context.SetResult(counters);
        context.ReportProgress(1);
        LogFinished(logger, provider.Kind, string.Join(", ", counters.Select(c => $"{c.Key}={c.Value}")));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Database maintenance on {Provider} finished: {Counters}")]
    private static partial void LogFinished(ILogger logger, Snugshelf.Core.Data.DatabaseKind provider, string counters);

    [LoggerMessage(Level = LogLevel.Error, Message = "Database maintenance failed: {Error}")]
    private static partial void LogFailed(ILogger logger, Exception exception, string error);
}

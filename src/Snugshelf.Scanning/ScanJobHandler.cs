using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;

namespace Snugshelf.Scanning;

/// <summary>
/// Job <c>scan</c> (Ziel = Bibliothek, <see cref="ScanJobParameters"/>): Voll-Scan ohne Ordner, sonst Teil-Scan. Result
/// counters only when set: <see cref="LibraryJobResults.TypeUnavailable"/> and <see cref="LibraryJobResults.ParseErrors"/>.
/// </summary>
public sealed class ScanJobHandler(LibraryScanner scanner) : IJobHandler
{
    public string Kind => JobKinds.Scan;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TargetType != JobTargetTypes.Library || context.TargetId is not { } libraryId)
            throw new JobFailedException(ScanErrors.InvalidTarget);
        var summary = await scanner.RunAsync(libraryId, context.ReadParameters<ScanJobParameters>(), context.ReportProgress, cancellationToken).ConfigureAwait(false);
        var counters = new Dictionary<string, long>(StringComparer.Ordinal);
        if (summary.TypeUnavailable)
            counters[LibraryJobResults.TypeUnavailable] = 1;
        if (summary.ParseErrors > 0)
            counters[LibraryJobResults.ParseErrors] = summary.ParseErrors;
        if (counters.Count > 0)
            context.SetResult(counters);
    }
}

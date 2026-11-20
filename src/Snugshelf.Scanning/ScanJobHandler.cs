using Snugshelf.Core.Jobs;

namespace Snugshelf.Scanning;

/// <summary>Job <c>scan</c> (Ziel = Bibliothek, <see cref="ScanJobParameters"/>): Voll-Scan ohne Ordner, sonst Teil-Scan.</summary>
public sealed class ScanJobHandler(LibraryScanner scanner) : IJobHandler
{
    public string Kind => JobKinds.Scan;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TargetType != JobTargetTypes.Library || context.TargetId is not { } libraryId)
            throw new JobFailedException(ScanErrors.InvalidTarget);
        await scanner.RunAsync(libraryId, context.ReadParameters<ScanJobParameters>(), context.ReportProgress, cancellationToken).ConfigureAwait(false);
    }
}

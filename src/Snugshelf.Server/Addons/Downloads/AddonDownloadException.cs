using Snugshelf.Core.Problems;

namespace Snugshelf.Server.Addons.Downloads;

/// <summary>
/// A download was refused or failed: <c>addon.url_not_allowed</c> (400), <c>addon.download_failed</c> (502),
/// <c>addon.package_too_large</c> (413) or, for an index, <c>addon.repository_invalid</c> (400). Thrown by
/// <see cref="IAddonDownloader"/> and by reading <see cref="AddonDownload.Content"/>; <see cref="Exception.Message"/> is
/// the English problem title.
/// </summary>
public sealed class AddonDownloadException(int status, string code, string message, ProblemText? text = null, Exception? inner = null)
    : Exception(message, inner), IProblemOutcome
{
    public int Status { get; } = status;

    public string Code { get; } = code;

    public ProblemText? Text { get; } = text;

    string? IProblemOutcome.Code => Code;

    string? IProblemOutcome.Message => Message;

    IReadOnlyList<ProblemField>? IProblemOutcome.Fields => null;
}

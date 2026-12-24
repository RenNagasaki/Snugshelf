using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Server.Addons.Downloads;
using Snugshelf.Server.Addons.Install;

namespace Snugshelf.Server.Addons.Repositories;

/// <summary>Reads a repository index live (no cache) and validates it.</summary>
public sealed class AddonIndexReader(IAddonDownloader downloader)
{
    /// <summary>The index at <paramref name="url"/>, or the download or schema failure.</summary>
    public async Task<AddonOutcome<AddonRepositoryIndex>> ReadAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            var json = await downloader.FetchIndexAsync(url, cancellationToken).ConfigureAwait(false);
            return AddonRepositoryIndex.Parse(json);
        }
        catch (AddonDownloadException e)
        {
            return AddonProblem.From(e);
        }
        catch (AddonRepositoryIndexException e)
        {
            return new AddonProblem(StatusCodes.Status400BadRequest, AddonInstallErrors.RepositoryInvalid, e.Message);
        }
    }
}

/// <summary>Removes admin notices that no longer apply (the update check, a removed repository).</summary>
internal static class AddonNoticeRows
{
    public static Task<int> ClearAsync(SnugshelfDbContext db, string code, IReadOnlyCollection<string> scopes, CancellationToken cancellationToken)
    {
        if (scopes.Count == 0)
            return Task.FromResult(0);
        return db.AdminNotices.Where(n => n.Code == code && scopes.Contains(n.Scope)).ExecuteDeleteAsync(cancellationToken);
    }

    public static string RepositoryScope(Guid repositoryId) => repositoryId.ToString("D");

    /// <summary>The text of <c>addon.not_found</c> for an index that does not list the asked addon version.</summary>
    public static ProblemText EntryNotListedText() => ProblemText.Of("problems.addon.not_found.repository_entry");
}

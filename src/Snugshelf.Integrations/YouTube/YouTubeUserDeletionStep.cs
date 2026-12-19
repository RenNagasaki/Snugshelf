using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Users;

namespace Snugshelf.Integrations.YouTube;

/// <summary>
/// User deletion (D164 (2)): the rows go with <c>SocialUserDeletionStep</c>; this step reads the refresh token before
/// them and, after the commit, drops the user's caches and revokes the token at Google (best effort, in the background).
/// </summary>
public sealed partial class YouTubeUserDeletionStep(YouTubeAccountService accounts, YouTubeApi api, ILogger<YouTubeUserDeletionStep> logger)
    : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = [];

    public int Order => 35;

    /// <summary>The last revoke started after a commit (tests wait for it).</summary>
    public Task LastRevoke { get; private set; } = Task.CompletedTask;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var encrypted = await db.YouTubeAccountLinks.AsNoTracking().Where(l => l.UserId == context.UserId).Select(l => l.RefreshTokenEncrypted)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (encrypted is null)
            return;
        var userId = context.UserId;
        context.AfterCommit.Add(new AfterCommit(() =>
        {
            accounts.Forget(userId);
            if (accounts.Decrypt(encrypted) is { } token)
                LastRevoke = RevokeAsync(token);
        }));
    }

    private async Task RevokeAsync(string token)
    {
        try
        {
            if (!await api.RevokeAsync(token, CancellationToken.None).ConfigureAwait(false))
                LogRevokeFailed(logger, null);
        }
        catch (Exception e)
        {
            LogRevokeFailed(logger, e);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Revoking the YouTube token of a deleted user failed")]
    private static partial void LogRevokeFailed(ILogger logger, Exception? exception);
}

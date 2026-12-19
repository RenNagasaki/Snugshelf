using Snugshelf.Core.Data;

namespace Snugshelf.Core.Tests.YouTube;

public sealed class YouTubeLockKeysTests
{
    private static readonly Guid User = Guid.Parse("0193a1b2-0000-7000-8000-00000000000b");

    [Fact]
    public void Account_key_names_the_user()
    {
        Assert.Equal("youtube-account:0193a1b2-0000-7000-8000-00000000000b", JobLockKeys.YouTubeAccount(User));
    }

    [Fact]
    public void Account_key_ranks_between_request_sends_and_import_rematch()
    {
        string[] expected =
        [
            JobLockKeys.RequestSend(User, Snugshelf.Core.Catalogue.CatalogueId.Parse("tmdb:603")), JobLockKeys.YouTubeAccount(User),
            JobLockKeys.ImportRematch,
        ];
        var sorted = expected.Reverse().ToList();

        sorted.Sort(JobLockKeys.Compare);

        Assert.Equal(expected, sorted);
        Assert.Equal(36, JobLockKeys.Rank(JobLockKeys.YouTubeAccount(User)));
    }
}

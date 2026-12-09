using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Tests.Requests;

public sealed class RequestLockKeysTests
{
    private static readonly Guid User = Guid.Parse("0193a1b2-0000-7000-8000-00000000000a");

    [Fact]
    public void Keys_name_the_user_and_the_title_with_a_lowercase_kind()
    {
        Assert.Equal("media-request-user:0193a1b2-0000-7000-8000-00000000000a", JobLockKeys.MediaRequestUser(User));
        Assert.Equal("arr-request:movie:603", JobLockKeys.ArrRequest(DiscoverKind.Movie, "603"));
        Assert.Equal("arr-request:show:1399", JobLockKeys.ArrRequest(DiscoverKind.Show, "1399"));
    }

    [Fact]
    public void Request_keys_rank_between_cleanup_run_and_import_rematch()
    {
        string[] expected =
        [
            JobLockKeys.CleanupRun, JobLockKeys.MediaRequestUser(User), JobLockKeys.ArrRequest(DiscoverKind.Movie, "603"),
            JobLockKeys.ImportRematch,
        ];
        var sorted = expected.Reverse().ToList();

        sorted.Sort(JobLockKeys.Compare);

        Assert.Equal(expected, sorted);
        Assert.Equal(32, JobLockKeys.Rank(JobLockKeys.MediaRequestUser(User)));
        Assert.Equal(34, JobLockKeys.Rank(JobLockKeys.ArrRequest(DiscoverKind.Show, "1")));
    }
}

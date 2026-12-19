using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Tests.Requests;

public sealed class RequestLockKeysTests
{
    private static readonly Guid User = Guid.Parse("0193a1b2-0000-7000-8000-00000000000a");

    private static readonly Guid Service = Guid.Parse("0193a1b2-0000-7000-8000-00000000000c");

    [Fact]
    public void Keys_name_the_user_and_the_title_with_a_lowercase_kind()
    {
        Assert.Equal("media-request-user:0193a1b2-0000-7000-8000-00000000000a", JobLockKeys.MediaRequestUser(User));
        Assert.Equal("request-title:movie:tmdb:603", JobLockKeys.RequestTitle(DiscoverKind.Movie, CatalogueId.Parse("tmdb:603")));
        Assert.Equal("request-title:show:tmdb:1399", JobLockKeys.RequestTitle(DiscoverKind.Show, CatalogueId.Parse("tmdb:1399")));
        Assert.Equal("request-send:0193a1b2-0000-7000-8000-00000000000c:tmdb:603", JobLockKeys.RequestSend(Service, CatalogueId.Parse("tmdb:603")));
    }

    [Fact]
    public void Request_keys_rank_between_cleanup_run_and_import_rematch()
    {
        string[] expected =
        [
            JobLockKeys.CleanupRun, JobLockKeys.MediaRequestUser(User), JobLockKeys.RequestTitle(DiscoverKind.Movie, CatalogueId.Parse("tmdb:603")),
            JobLockKeys.RequestSend(Service, CatalogueId.Parse("tmdb:603")), JobLockKeys.ImportRematch,
        ];
        var sorted = expected.Reverse().ToList();

        sorted.Sort(JobLockKeys.Compare);

        Assert.Equal(expected, sorted);
        Assert.Equal(32, JobLockKeys.Rank(JobLockKeys.MediaRequestUser(User)));
        Assert.Equal(33, JobLockKeys.Rank(JobLockKeys.RequestTitle(DiscoverKind.Show, CatalogueId.Parse("tmdb:1"))));
        Assert.Equal(34, JobLockKeys.Rank(JobLockKeys.RequestSend(Service, CatalogueId.Parse("tmdb:1"))));
    }
}

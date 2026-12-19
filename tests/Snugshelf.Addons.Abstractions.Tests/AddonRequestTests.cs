using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Items;

namespace Snugshelf.Addons.Abstractions.Tests;

public sealed class AddonRequestTests
{
    private sealed class Request(Dictionary<string, string[]> query) : AddonRequest
    {
        public override IReadOnlyDictionary<string, string> RouteValues { get; } = new Dictionary<string, string>();

        public override Guid UserId => Guid.Empty;

        public override bool IsAdmin => false;

        public override AddonViewer Viewer => new(Guid.Empty, false);

        public override string Language => "en";

        public override IServiceProvider Services => throw new NotSupportedException();

        public override CancellationToken RequestAborted => CancellationToken.None;

        public override IReadOnlyList<string> GetQueryValues(string name) => query.TryGetValue(name, out var values) ? values : [];

        public override ValueTask<T?> ReadJsonAsync<T>() where T : default => throw new NotSupportedException();
    }

    [Fact]
    public void Get_query_returns_the_first_value_or_null()
    {
        var request = new Request(new() { ["tag"] = ["a", "b"], ["empty"] = [] });

        Assert.Equal(("a", (string?)null, (string?)null), (request.GetQuery("tag"), request.GetQuery("empty"), request.GetQuery("missing")));
    }
}

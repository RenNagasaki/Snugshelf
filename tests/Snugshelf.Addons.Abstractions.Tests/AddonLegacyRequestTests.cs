using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Items;

namespace Snugshelf.Addons.Abstractions.Tests;

public sealed class AddonLegacyRequestTests
{
    private static readonly Guid Caller = Guid.Parse("5d3c2f7e-0c1b-4a55-9a57-1f0f6f1c7a01");

    private sealed class Request(Guid? callerId, bool isAdmin) : AddonLegacyRequest
    {
        public override Guid? CallerId => callerId;

        public override string BasePath => "/shelf";

        public override IReadOnlyDictionary<string, string> RouteValues { get; } = new Dictionary<string, string>();

        public override bool IsAdmin => isAdmin;

        public override string Language => "en";

        public override IServiceProvider Services => throw new NotSupportedException();

        public override CancellationToken RequestAborted => CancellationToken.None;

        public override IReadOnlyList<string> GetQueryValues(string name) => [];

        public override ValueTask<T?> ReadJsonAsync<T>() where T : default => throw new NotSupportedException();

        protected override string BuildAbsoluteUrl(string path) => "https://media.example.org" + BasePath + path;
    }

    [Fact]
    public void A_signed_in_caller_gives_user_id_and_viewer()
    {
        var request = new Request(Caller, isAdmin: true);

        Assert.Equal((Caller, new AddonViewer(Caller, true)), (request.UserId, request.Viewer));
    }

    [Fact]
    public void An_anonymous_caller_has_no_user_id_and_no_viewer()
    {
        var request = new Request(null, isAdmin: false);

        Assert.Throws<InvalidOperationException>(() => request.UserId);
        Assert.Throws<InvalidOperationException>(() => request.Viewer);
    }

    [Fact]
    public void An_absolute_url_is_built_from_a_server_path() =>
        Assert.Equal("https://media.example.org/shelf/api/v1/callback", new Request(Caller, isAdmin: false).GetAbsoluteUrl("/api/v1/callback"));

    [Theory]
    [InlineData("//host")]
    [InlineData("api/v1/callback")]
    public void An_absolute_url_refuses_anything_but_a_server_path(string path) =>
        Assert.Throws<ArgumentException>(() => new Request(Caller, isAdmin: false).GetAbsoluteUrl(path));
}

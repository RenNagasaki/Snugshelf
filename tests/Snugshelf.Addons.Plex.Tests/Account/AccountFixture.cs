using System.Net;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.Addons.Plex.Tests;

/// <summary>The three capabilities over the fake Plex; <see cref="Clock"/> fires the waits after a 429 at once and keeps them.</summary>
internal sealed class AccountFixture
{
    public const string OwnerToken = "synthetic-owner-token-0001";

    public const string UserToken = "synthetic-user-token-0002";

    public const string Discover = "discover.provider.plex.tv";

    public const string Metadata = "metadata.provider.plex.tv";

    public const string Community = "community.plex.tv";

    public static readonly ImportConnection Connection = new(PlexFakeServer.Url, OwnerToken);

    public static readonly ImportAccount Owner = Account("1");

    public static readonly ImportAccount Friend = Account("1002");

    public static readonly ImportAccount Hidden = Account("1003");

    public AccountFixture()
        : this(null)
    {
    }

    public AccountFixture(HttpMessageHandler? handler)
    {
        Plex = new PlexFixture(handler ?? new EndingHandler(Server.CreateHandler()), fireAtOnce: TimeSpan.FromSeconds(4));
        var api = new PlexTvApi(Plex.Client, Plex.Guids, Plex.Context);
        Watchlists = new PlexWatchlists(api, Plex.Budget);
        Profiles = new PlexAccountProfiles(Plex.Client, api, Plex.Budget);
        SelfImport = new PlexSelfImport(Plex.Client, api, Plex.Identity, Plex.Budget);
    }

    public PlexFakeServer Server { get; } = new();

    public PlexFixture Plex { get; }

    public TestClock Clock => Plex.Clock;

    public PlexWatchlists Watchlists { get; }

    public PlexAccountProfiles Profiles { get; }

    public PlexSelfImport SelfImport { get; }

    public static ImportAccount Account(string key) => new(key, "x", null, ImportAccountAccess.Full);

    public IReadOnlyList<string> Calls => [.. Server.Requests.Select(r => $"{r.Method} {r.Host}/{r.Path}{r.Uri.Query}")];

    public AccountFixture Answer(string host, string path, string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        Server.On(r => r.Host == host && r.Path == path ? new PlexResponse(status, body) : null);
        return this;
    }

    /// <summary>The users of plex.tv: the owner, a friend, a friend who hides the watchlist, no Plex Home.</summary>
    public AccountFixture WithUsers() =>
        Answer("plex.tv", "api/v2/user", """{"id":1,"uuid":"owner-uuid","title":"Owner","thumb":"https://plex.tv/users/owner/avatar"}""")
            .Answer("plex.tv", "api/v2/friends", """
                [{"id":1002,"uuid":"friend-uuid","title":"Friend","username":"friend","thumb":"https://plex.tv/users/friend/avatar","home":false},
                 {"id":1003,"uuid":"hidden-uuid","title":"Hidden","home":false}]
                """)
            .Answer("plex.tv", "api/home/users", """<MediaContainer size="0"></MediaContainer>""");
}

/// <summary>Takes no request after its token has ended, like a real handler; the fake Plex does not look at the token.</summary>
internal sealed class EndingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return base.SendAsync(request, cancellationToken);
    }
}

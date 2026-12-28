using Microsoft.AspNetCore.Http;
using Snugshelf.Server.Addons.Http;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Addons.Legacy;

/// <summary>The URL rules shared with addons give the YouTube redirect URI for every combination of base URL and path base.</summary>
public sealed class ServerUrlsTests
{
    [Theory]
    [InlineData(null, "", "https://media.example.org:8443")]
    [InlineData("", "/proxy", "https://media.example.org:8443/proxy")]
    [InlineData("/media", "", "https://media.example.org:8443/media")]
    [InlineData("/media", "/media", "https://media.example.org:8443/media")]
    [InlineData(null, "/b\u00fccher", "https://media.example.org:8443/b%C3%BCcher")]
    public void An_absolute_url_has_the_origin_of_the_request_and_the_public_base_path(string? baseUrl, string pathBase, string expected)
    {
        var request = new DefaultHttpContext().Request;
        (request.Scheme, request.Host, request.PathBase) = ("https", new HostString("media.example.org", 8443), new PathString(pathBase));

        var url = ServerUrls.Absolute(request, baseUrl, "/api/v1/youtube/oauth/callback");

        Assert.Equal(expected + "/api/v1/youtube/oauth/callback", url);
        Assert.Equal(YouTubeEndpoints.RedirectUri(request, baseUrl), url);
    }
}

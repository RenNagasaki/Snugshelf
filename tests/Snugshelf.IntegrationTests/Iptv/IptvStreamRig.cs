using System.Net;
using Snugshelf.IntegrationTests.Devices;
using Snugshelf.IntegrationTests.Http;
using Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Devices;

namespace Snugshelf.IntegrationTests.Iptv;

/// <summary>A 302 of the stream route: the absolute <see cref="Location"/> and its path relative to the base, as the rig requests it.</summary>
public sealed record IptvTune(Uri Location)
{
    public string Relative => Location.AbsolutePath.TrimStart('/');

    public string Segment(long sequence) => Relative[..(Relative.LastIndexOf('/') + 1)] + $"seg/{sequence}.m4s";
}

/// <summary>
/// The IPTV stream route on <see cref="LiveViewerRig"/> (fake live runtime), as an IPTV client calls it: the key only in
/// <c>api_key</c>, redirects not followed, from loopback unless a client address is named.
/// </summary>
public static class IptvStreamRig
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string StreamPath(Guid channelId) => $"/api/v1/iptv/channels/{channelId}/stream.m3u8";

    public static Task<ApiKeyCreated> KeyAsync(this LiveViewerRig rig, AuthTokens tokens, string name = "IPTV") =>
        ApiKeyApi.CreateAsync(rig.Host, tokens.AccessToken, name);

    public static async Task<HttpResponseMessage> TuneResponseAsync(this LiveViewerRig rig, string key, Guid? channelId = null, string? clientIp = null,
        HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, StreamPath(channelId ?? rig.ChannelId) + "?api_key=" + Uri.EscapeDataString(key));
        if (clientIp is not null)
            ClientAddressFilter.SetOn(request, IPAddress.Parse(clientIp));
        return await rig.Host.Client.SendAsync(request, Ct);
    }

    /// <summary>The tune-in, expects 302 with <c>Cache-Control: private, no-store</c>.</summary>
    public static async Task<IptvTune> TuneOkAsync(this LiveViewerRig rig, string key, Guid? channelId = null)
    {
        using var response = await rig.TuneResponseAsync(key, channelId);
        Assert.True(response.StatusCode == HttpStatusCode.Found, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal("private, no-store", response.Headers.NonValidated["Cache-Control"].ToString());
        return new IptvTune(response.Headers.Location!);
    }

    public static async Task<(HttpStatusCode Status, string? Code)> TuneProblemAsync(this LiveViewerRig rig, string key, Guid? channelId = null, string? clientIp = null)
    {
        using var response = await rig.TuneResponseAsync(key, channelId, clientIp);
        return (response.StatusCode, await LiveViewerRig.CodeAsync(response));
    }

    public static async Task<(HttpStatusCode Status, string? Code)> ProblemAsync(this LiveViewerRig rig, string relative)
    {
        using var response = await rig.GetAsync(relative);
        return (response.StatusCode, response.StatusCode == HttpStatusCode.OK ? null : await LiveViewerRig.CodeAsync(response));
    }
}

using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Events;
using Snugshelf.Data.Notices;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Tests;

/// <summary>
/// Forwarded-Header nur von <c>Http:TrustedProxies</c> (D10, §11, M0-Sicherheitstest T9) und die Warnung beim ersten
/// <c>X-Forwarded-For</c> ohne vertraute Proxys (D58). Beobachtet über <c>Admin:AllowedNetworks</c>: Der Admin-Endpunkt
/// antwortet nur, wenn der Server die erwartete Client-Adresse sieht.
/// </summary>
public sealed class ForwardedHeaderTests
{
    private const string AdminNotices = "/api/v1/admin/notices";
    private const string Proxy = "203.0.113.5";
    private const string LanClient = "10.1.2.3";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpResponseMessage> GetAsAdminAsync(PublicAccessFactory factory, string remote, string? forwardedFor = null, string? forwardedProto = null)
    {
        using var client = factory.CreateClientFrom(remote);
        using var request = new HttpRequestMessage(HttpMethod.Get, AdminNotices);
        request.Headers.Authorization = TestAuth.Admin(Guid.NewGuid());
        // Die HSTS-Middleware lässt localhost aus, wie der TestServer heißt.
        request.Headers.Host = "media.example.org";
        if (forwardedFor is not null)
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        if (forwardedProto is not null)
            request.Headers.Add("X-Forwarded-Proto", forwardedProto);
        return await client.SendAsync(request, Ct);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return doc.RootElement.GetProperty("code").GetString();
    }

    [Fact]
    public async Task Spoofed_forwarded_for_is_ignored_without_trusted_proxies()
    {
        using var factory = new PublicAccessFactory(new Dictionary<string, string?> { ["Admin:AllowedNetworks"] = "10.0.0.0/8" });

        using var response = await GetAsAdminAsync(factory, Proxy, forwardedFor: LanClient);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("auth.admin_network_denied", await CodeAsync(response));
    }

    [Fact]
    public async Task Forwarded_for_from_a_trusted_proxy_sets_the_client_address()
    {
        using var factory = new PublicAccessFactory(new Dictionary<string, string?>
        {
            ["Admin:AllowedNetworks"] = "10.0.0.0/8",
            ["Http:TrustedProxies"] = Proxy,
        });

        using var allowed = await GetAsAdminAsync(factory, Proxy, forwardedFor: LanClient);
        using var withoutHeader = await GetAsAdminAsync(factory, Proxy);

        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, withoutHeader.StatusCode);
    }

    [Fact]
    public async Task Forwarded_for_from_an_untrusted_address_is_ignored_even_with_trusted_proxies()
    {
        using var factory = new PublicAccessFactory(new Dictionary<string, string?>
        {
            ["Admin:AllowedNetworks"] = "10.0.0.0/8",
            ["Http:TrustedProxies"] = Proxy,
        });

        using var response = await GetAsAdminAsync(factory, "198.51.100.7", forwardedFor: LanClient);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Chain_stops_at_the_first_untrusted_hop()
    {
        // Client fälscht „10.1.2.3“ vor seiner echten Adresse, der vertraute Proxy hängt die echte an.
        using var factory = new PublicAccessFactory(new Dictionary<string, string?>
        {
            ["Admin:AllowedNetworks"] = "10.0.0.0/8",
            ["Http:TrustedProxies"] = Proxy,
        });

        using var response = await GetAsAdminAsync(factory, Proxy, forwardedFor: $"{LanClient}, 198.51.100.7");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Admin_networks_do_not_restrict_without_a_list()
    {
        using var factory = new PublicAccessFactory();

        using var response = await GetAsAdminAsync(factory, "198.51.100.7");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task First_forwarded_for_without_trusted_proxies_warns_once_in_log_and_notice()
    {
        using var factory = new PublicAccessFactory();

        using (await GetAsAdminAsync(factory, Proxy, forwardedFor: LanClient)) { }
        using (await GetAsAdminAsync(factory, Proxy, forwardedFor: "10.9.9.9")) { }

        var notices = await factory.Services.GetRequiredService<AdminNoticeService>().ListAsync(includeAcknowledged: true, Ct);
        var notice = Assert.Single(notices, n => n.Code == UntrustedForwardedHeaderWarning.NoticeCode);
        Assert.Equal(1, notice.Count);
        Assert.Single(factory.Logs.Events, e => e.Level == LogEventLevel.Warning
            && e.MessageTemplate.Text.Contains("X-Forwarded-For", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_warning_without_forwarded_for_or_with_trusted_proxies()
    {
        using var plain = new PublicAccessFactory();
        using var trusted = new PublicAccessFactory(new Dictionary<string, string?> { ["Http:TrustedProxies"] = Proxy });

        using (await GetAsAdminAsync(plain, Proxy)) { }
        using (await GetAsAdminAsync(trusted, Proxy, forwardedFor: LanClient)) { }

        foreach (var factory in new[] { plain, trusted })
        {
            var notices = await factory.Services.GetRequiredService<AdminNoticeService>().ListAsync(includeAcknowledged: true, Ct);
            Assert.DoesNotContain(notices, n => n.Code == UntrustedForwardedHeaderWarning.NoticeCode);
        }
    }

    [Fact]
    public async Task Hsts_only_on_https_from_a_trusted_proxy()
    {
        using var factory = new PublicAccessFactory(new Dictionary<string, string?> { ["Http:TrustedProxies"] = Proxy });

        using var https = await GetAsAdminAsync(factory, Proxy, forwardedFor: LanClient, forwardedProto: "https");
        using var spoofed = await GetAsAdminAsync(factory, "198.51.100.7", forwardedFor: LanClient, forwardedProto: "https");
        using var http = await GetAsAdminAsync(factory, Proxy, forwardedFor: LanClient);

        Assert.True(https.Headers.Contains("Strict-Transport-Security"));
        Assert.False(spoofed.Headers.Contains("Strict-Transport-Security"));
        Assert.False(http.Headers.Contains("Strict-Transport-Security"));
    }
}

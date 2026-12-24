using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Api;
using Snugshelf.Server.Addons.Downloads;
using Snugshelf.Server.Addons.Repositories;
using Snugshelf.Server.Tests.Addons.Downloads;

namespace Snugshelf.IntegrationTests.Addons.Api;

/// <summary>
/// An <see cref="AuthHost"/> with the repository and key endpoints, a signed-in admin <c>root</c> and a user <c>bob</c>,
/// a fake address check and a fake primary handler serving index files by URL (as <c>RepositoryHost</c>).
/// </summary>
public sealed class RepositoryApiHost : IAsyncDisposable
{
    public const string Password = "correct horse";
    public const string IndexUrl = "https://repo.example.org/index.json";
    public const string Base = "/api/v1/addons";

    private RepositoryApiHost(AuthHost host, FakeAddonWeb web, User root, string adminToken, string userToken)
    {
        Host = host;
        Web = web;
        Root = root;
        AdminToken = adminToken;
        UserToken = userToken;
    }

    public AuthHost Host { get; }

    public FakeAddonWeb Web { get; }

    public User Root { get; }

    public string AdminToken { get; }

    public string UserToken { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<RepositoryApiHost> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var web = new FakeAddonWeb();
        var addresses = new FakeAddressCheck();
        addresses.Hosts["repo.example.org"] = [IPAddress.Parse("192.168.1.10")];
        var host = await AuthHost.StartAsync(kind, postgres, Ct, s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IAddonAddressCheck>(addresses));
            s.AddHttpClient(AddonDownloader.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => web);
        });
        var root = await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var adminToken = (await host.LoginAsync("root", Password, Ct)).AccessToken;
        var userToken = (await host.LoginAsync("bob", Password, Ct)).AccessToken;
        return new RepositoryApiHost(host, web, root, adminToken, userToken);
    }

    public Task<HttpResponseMessage> GetAsync(string path, string? token = null) =>
        Host.SendAsync(HttpMethod.Get, Base + path, token ?? AdminToken, Ct);

    public Task<HttpResponseMessage> DeleteAsync(string path, string? token = null) =>
        Host.SendAsync(HttpMethod.Delete, Base + path, token ?? AdminToken, Ct);

    public Task<HttpResponseMessage> PostAsync(string path, object body, string? token = null) =>
        Host.SendJsonAsync(HttpMethod.Post, Base + path, token ?? AdminToken, body, Ct);

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return doc.RootElement.Clone();
    }

    public static async Task<(HttpStatusCode Status, string? Code)> ProblemAsync(HttpResponseMessage response) =>
        (response.StatusCode, await AuthHost.CodeAsync(response, Ct));

    /// <summary>Adds the repository at <see cref="IndexUrl"/> through the API (its index must be served) and returns its id.</summary>
    public async Task<Guid> AddRepositoryAsync()
    {
        using var response = await PostAsync("/repositories", new { url = IndexUrl });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("repository").GetProperty("id").GetGuid();
    }

    public async Task<List<SecurityAudit>> AuditsAsync(SecurityAuditKind kind)
    {
        await using var db = await Host.DbAsync(Ct);
        return (await db.SecurityAudits.AsNoTracking().ToListAsync(Ct)).Where(a => a.Kind == kind).ToList();
    }

    public async Task<(int Repositories, int Keys)> RowCountsAsync()
    {
        await using var db = await Host.DbAsync(Ct);
        return (await db.AddonRepositories.CountAsync(Ct), await db.AddonPublisherKeys.CountAsync(Ct));
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}

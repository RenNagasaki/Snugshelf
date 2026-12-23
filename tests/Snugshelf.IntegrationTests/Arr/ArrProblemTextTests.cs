using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// Server-localized problems of the instances and the webhook (D173): an admin site key that names a server path, by the
/// admin's <c>User.Locale</c> before the header, and the webhook texts by <c>Accept-Language</c>. Both providers.
/// </summary>
public sealed class ArrProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(HttpStatusCode Status, string? Code, string? Detail)> ReadAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
            return (response.StatusCode, root.GetProperty("code").GetString(), root.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
        }
    }

    private static async Task SetAdminLocaleAsync(ArrTestHost host, string? locale)
    {
        await using var db = await host.ContextAsync();
        await db.Users.Where(u => u.Id == host.AdminId).ExecuteUpdateAsync(u => u.SetProperty(x => x.Locale, locale), Ct);
    }

    private static Task<HttpResponseMessage> CreateWithDuplicateMappingAsync(ArrTestHost host, string? language = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/arr")
        {
            Content = JsonContent.Create(new
            {
                kind = ArrKind.Radarr, name = "Movies", baseUrl = "http://radarr.test", apiKey = FakeArrHandler.ApiKey,
                pathMappings = new[] { new { from = "/movies", to = "/srv/movies" }, new { from = "/movies/", to = "/srv/other" } },
            }, options: ArrTestHost.Json),
        };
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        if (language is not null)
            request.Headers.AcceptLanguage.ParseAdd(language);
        return host.Client.SendAsync(request, Ct);
    }

    private static Task<HttpResponseMessage> HookAsync(ArrTestHost host, Guid instance, string secret, string payload, string language)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/hooks/arr/{instance}") { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("arr:" + secret)));
        request.Headers.AcceptLanguage.ParseAdd(language);
        return host.Client.SendAsync(request, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_duplicate_path_mapping_names_the_path_in_the_admin_language(DatabaseKind kind)
    {
        await using var host = await ArrTestHost.StartAsync(kind, postgres);

        await SetAdminLocaleAsync(host, "de");
        var byLocale = await ReadAsync(await CreateWithDuplicateMappingAsync(host, "en"));
        await SetAdminLocaleAsync(host, null);
        var byHeader = await ReadAsync(await CreateWithDuplicateMappingAsync(host, "en"));

        Assert.Equal((HttpStatusCode.BadRequest, "arr.path_mapping_invalid", "Der Pfad „/movies“ der Instanz ist zweimal zugeordnet. Entferne eine der Zuordnungen."), byLocale);
        Assert.Equal("The instance path “/movies” is mapped twice. Remove one of the mappings.", byHeader.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Webhook_problems_follow_the_header(DatabaseKind kind)
    {
        await using var host = await ArrTestHost.StartAsync(kind, postgres);
        var created = await host.CreateInstanceAsync(ArrKind.Radarr);

        var notJsonDe = await ReadAsync(await HookAsync(host, created.Instance.Id, created.WebhookSecret, "{ not json", "de"));
        var notJsonEn = await ReadAsync(await HookAsync(host, created.Instance.Id, created.WebhookSecret, "{ not json", "en"));
        var wrongSecretDe = await ReadAsync(await HookAsync(host, created.Instance.Id, "wrong", "{}", "de"));
        var wrongSecretEn = await ReadAsync(await HookAsync(host, created.Instance.Id, "wrong", "{}", "en"));

        Assert.Equal((HttpStatusCode.BadRequest, "arr.webhook_payload_invalid", "Der Webhook hat Daten geschickt, die kein JSON sind. Prüf die Webhook-Verbindung der Instanz."), notJsonDe);
        Assert.Equal("The webhook sent data that is not JSON. Check the webhook connection of the instance.", notJsonEn.Detail);
        Assert.Equal((HttpStatusCode.Unauthorized, "arr.webhook_unauthorized",
            "Das Webhook-Passwort fehlt oder ist falsch. Trag in der Webhook-Verbindung das aktuelle Webhook-Secret ein."), wrongSecretDe);
        Assert.Equal("The webhook password is missing or wrong. Enter the current webhook secret in the webhook connection.", wrongSecretEn.Detail);
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Iptv;

/// <summary>
/// The refused IPTV key answers in the language of <c>Accept-Language</c> only (D173, middleware problem): a JWT of a user
/// whose locale is German never makes the 401 German. Both providers.
/// </summary>
public sealed class IptvProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(HttpStatusCode Status, string? Code, string? Detail)> GetAsync(IptvHost iptv, string bearer, string language)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, IptvHost.PlaylistPath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await iptv.Host.Client.SendAsync(request, Ct);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        return (response.StatusCode, root.GetProperty("code").GetString(), root.GetProperty("detail").GetString());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_key_answers_in_the_header_language_even_for_a_signed_in_user_with_a_german_locale(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres);
        await using (var db = await iptv.Host.DbAsync(Ct))
            await db.Users.Where(u => u.Id == iptv.Anna.UserId).ExecuteUpdateAsync(u => u.SetProperty(x => x.Locale, "de"), Ct);

        var english = await GetAsync(iptv, iptv.Anna.AccessToken, "en");
        var german = await GetAsync(iptv, iptv.Anna.AccessToken, "de");

        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.Unauthorized, "You are not signed in. Sign in and try again."), english);
        Assert.Equal("Du bist nicht angemeldet. Melde dich an und versuch es noch einmal.", german.Detail);
    }
}

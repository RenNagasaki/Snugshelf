using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Settings;

namespace Snugshelf.IntegrationTests.Social;

/// <summary>The admin contact (VIEWS.md 8.2): set by admins in the server settings, read by every signed-in user. Both providers.</summary>
public sealed class ServerContactTests(PostgresFixture postgres)
{
    private static async Task<string?> ContactAsync(ItemHost host, Guid user) =>
        (await host.ReadAsync<ServerContactView>(await host.SendAsync(HttpMethod.Get, "/server/contact", userId: user))).Contact;

    private static Task<HttpResponseMessage> PutAsync(ItemHost host, object body, Guid? user = null) =>
        host.SendAsync(HttpMethod.Put, "/server-settings", body, user);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Admins_set_the_contact_trimmed_up_to_500_characters_and_users_read_it(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var language = (await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Get, "/server-settings"))).MetadataLanguage;

        Assert.Null(await ContactAsync(host, user));
        var saved = await host.ReadAsync<ServerSettingsView>(await PutAsync(host, new { metadataLanguage = language, adminContact = "  admin@example.org  " }));
        Assert.Equal("admin@example.org", saved.AdminContact);
        Assert.Equal("admin@example.org", await ContactAsync(host, user));

        var kept = await host.ReadAsync<ServerSettingsView>(await PutAsync(host, new { metadataLanguage = language, themeVolume = 40 }));
        Assert.Equal("admin@example.org", kept.AdminContact);

        var longest = " " + new string('c', 500) + " ";
        Assert.Equal(new string('c', 500), (await host.ReadAsync<ServerSettingsView>(await PutAsync(host, new { metadataLanguage = language, adminContact = longest }))).AdminContact);
        var tooLong = await PutAsync(host, new { metadataLanguage = language, adminContact = new string('c', 501) });
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (tooLong.StatusCode, await ItemHost.CodeAsync(tooLong)));
        Assert.Equal(new string('c', 500), await ContactAsync(host, user));

        var byUser = await PutAsync(host, new { metadataLanguage = language, adminContact = "me" }, user);
        Assert.Equal(HttpStatusCode.Forbidden, byUser.StatusCode);

        Assert.Null((await host.ReadAsync<ServerSettingsView>(await PutAsync(host, new { metadataLanguage = language, adminContact = "   " }))).AdminContact);
        Assert.Null(await ContactAsync(host, user));
    }
}

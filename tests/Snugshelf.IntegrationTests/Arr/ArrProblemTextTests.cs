using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// Server-localized problems of the instances and the webhook (D173): an admin site key that names a server path, by the
/// admin's <c>User.Locale</c> before the header, the webhook texts and the refusals of instance and target changes by
/// <c>Accept-Language</c>, with the texts from before the addon (D180). Both providers.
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
                kind = ArrApp.Radarr, name = "Movies", baseUrl = "http://radarr.test", apiKey = FakeArrHandler.ApiKey,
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
        var created = await host.CreateInstanceAsync(ArrApp.Radarr);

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

    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static async Task AssertRefusedAsync(HttpStatusCode status, string code, string german, string english, Func<string, Task<HttpResponseMessage>> send)
    {
        Assert.Equal((status, code, german), await ReadAsync(await send("de")));
        Assert.Equal((status, code, english), await ReadAsync(await send("en")));
    }

    private static object Instance(string baseUrl) => new { name = "Radarr", baseUrl };

    private static object Target(string name, bool isDefault = false, long? version = null) =>
        new { name, isDefault, qualityProfileId = 6, rootFolderPath = "/movies", version };

    private static ExternalServiceTarget Rival(Guid serviceId) => ArrRows.Target(serviceId, ArrApp.Radarr, "Rival", 6, "/movies", T0, isDefault: true);

    private static async Task AddExecutingDeletionAsync(ArrTestHost host, Guid instance)
    {
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync(VideoTypeNames.Movies, folder);
        await using var db = await host.ContextAsync();
        var item = new Item
        {
            LibraryId = library.Id, Kind = VideoKinds.Movie, Title = "Dune", SortTitle = "Dune", AddedAt = T0, AddedAtSource = AddedAtSource.Scan,
            CreatedAt = T0, UpdatedAt = T0,
        };
        db.AddRange(item, new CleanupCandidate
        {
            ItemId = item.Id, LibraryId = library.Id, State = CleanupCandidateState.Executing, Action = CleanupAction.DeleteViaManager,
            Step = CleanupStep.FilesDeleting, DeleteAt = T0, CreatedAt = T0, ChangedAt = T0,
            FilesDeleted = CleanupFiles.Write([new CleanupDeletedFile(Guid.CreateVersion7(), Path.Combine(folder, "Dune.mkv"), 5, "611", instance, "61")]),
        });
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_change_of_an_instance_during_a_cleanup_run_is_refused_in_the_language_of_the_header(DatabaseKind kind)
    {
        await using var host = await ArrTestHost.StartAsync(kind, postgres);
        var id = (await host.CreateInstanceAsync(ArrApp.Radarr)).Instance.Id;
        await using var run = await host.Host.Services.GetRequiredService<IJobLock>().TryAcquireAsync(JobLockKeys.CleanupRun, Ct);
        Assert.NotNull(run);

        await AssertRefusedAsync(HttpStatusCode.Conflict, "cleanup.run_in_progress",
            "Gerade läuft ein Löschlauf. Warte, bis er fertig ist, und versuch es dann noch einmal.",
            "A cleanup run is in progress. Wait until it is done, then try again.",
            language => host.SendAsync(HttpMethod.Put, $"/integrations/arr/{id}", Instance("http://other.test"), language: language));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_an_instance_in_use_names_the_reason_and_the_number_of_open_duties_in_the_language_of_the_header(DatabaseKind kind)
    {
        await using var host = await ArrTestHost.StartAsync(kind, postgres);
        var id = (await host.CreateInstanceAsync(ArrApp.Radarr)).Instance.Id;
        Task<HttpResponseMessage> DeleteAsync(string language) => host.SendAsync(HttpMethod.Delete, $"/integrations/arr/{id}", language: language);
        async Task AddDutyAsync(int movie)
        {
            await using var db = await host.ContextAsync();
            db.ExternalPendingActions.Add(ArrRows.Unmonitor(id, ArrRows.UnmonitorMovie, $$"""{"movieId":{{movie}}}"""));
            await db.SaveChangesAsync(Ct);
        }

        await AddExecutingDeletionAsync(host, id);
        await AssertRefusedAsync(HttpStatusCode.Conflict, "arr.instance_busy",
            "Über diesen Dienst wird gerade etwas gelöscht. Versuch es noch einmal, wenn das Löschen fertig ist.",
            "Something is being deleted through this service right now. Try again when the deletion has finished.", DeleteAsync);

        await AddDutyAsync(21);
        await AssertRefusedAsync(HttpStatusCode.Conflict, "arr.unmonitor_pending",
            "1 über diese Instanz gelöschter Titel muss dort noch aus der Überwachung genommen werden. "
            + "Warte auf den nächsten Lauf der Löschregeln oder prüf die Verbindung.",
            "1 title deleted through this instance still has to be unmonitored there. Wait for the next cleanup run or check the connection.", DeleteAsync);

        await AddDutyAsync(22);
        await AssertRefusedAsync(HttpStatusCode.Conflict, "arr.unmonitor_pending",
            "2 über diese Instanz gelöschte Titel müssen dort noch aus der Überwachung genommen werden. "
            + "Warte auf den nächsten Lauf der Löschregeln oder prüf die Verbindung.",
            "2 titles deleted through this instance still have to be unmonitored there. Wait for the next cleanup run or check the connection.", DeleteAsync);

        await using var context = await host.ContextAsync();
        Assert.Equal(id, (await context.ExternalServices.AsNoTracking().SingleAsync(Ct)).Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_taken_target_name_and_a_default_saved_at_the_same_time_are_refused_in_the_language_of_the_header(DatabaseKind kind)
    {
        var race = new ServiceWriteRace();
        await using var host = await ArrTestHost.StartAsync(kind, postgres, race.Use);
        var id = (await host.CreateInstanceAsync(ArrApp.Radarr)).Instance.Id;
        var other = (await host.CreateInstanceAtAsync(ArrApp.Radarr, "radarr4k.test")).Instance.Id;
        Task<HttpResponseMessage> CreateAsync(object target, string language) =>
            host.SendAsync(HttpMethod.Post, $"/integrations/arr/{id}/targets", target, language: language);
        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(Target("HD"), "en")).StatusCode);

        await AssertRefusedAsync(HttpStatusCode.BadRequest, "arr.target_name_taken",
            "Diese Instanz hat schon ein Anfrageziel mit diesem Namen. Wähl einen anderen Namen.",
            "This instance already has a request target with this name. Choose a different name.", language => CreateAsync(Target("HD"), language));

        await AssertRefusedAsync(HttpStatusCode.Conflict, "arr.target_conflict",
            "Gleichzeitig wurde eine andere Vorgabe dieser Art und Qualität gespeichert. Lade die Seite neu und versuch es noch einmal.",
            "Another default of this kind and quality was saved at the same time. Reload the page and try again.", async language =>
            {
                await using (var db = await host.ContextAsync())
                    await db.ExternalServiceTargets.Where(t => t.ServiceId == other).ExecuteDeleteAsync(Ct);
                race.BeforeSave(SaveRivalAsync);
                return await CreateAsync(Target("Standard", isDefault: true), language);
            });

        await using var context = await host.ContextAsync();
        Assert.Equal(["HD"], await context.ExternalServiceTargets.AsNoTracking().Where(t => t.ServiceId == id).Select(t => t.Name).ToListAsync(Ct));

        // SQLite has one writer at a time, so there the rival default can only come in with the same save.
        async Task SaveRivalAsync(DbContext saving)
        {
            if (kind == DatabaseKind.Sqlite)
            {
                saving.Add(Rival(other));
                return;
            }
            await using var db = await host.ContextAsync();
            db.ExternalServiceTargets.Add(Rival(other));
            await db.SaveChangesAsync(Ct);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_change_that_loses_against_another_one_is_refused_in_the_language_of_the_header(DatabaseKind kind)
    {
        const string german = "Der Titel wurde inzwischen geändert. Lade die Seite neu und versuch es noch einmal.";
        const string english = "The title was changed in the meantime. Reload the page and try again.";
        var race = new ServiceWriteRace();
        await using var host = await ArrTestHost.StartAsync(kind, postgres, race.Use);
        var id = (await host.CreateInstanceAsync(ArrApp.Radarr)).Instance.Id;
        var target = await host.CreateTargetAsync(id, ArrApp.Radarr);

        var targetVersion = 0L;
        await AssertRefusedAsync(HttpStatusCode.Conflict, "item.conflict", german, english, async language =>
        {
            race.BeforeTransaction(async () =>
            {
                await using var db = await host.ContextAsync();
                (await db.ExternalServiceTargets.SingleAsync(t => t.Id == target, Ct)).Name = "Other " + language;
                await db.SaveChangesAsync(Ct);
            });
            return await host.SendAsync(HttpMethod.Put, $"/integrations/arr/targets/{target}", Target("Mine", version: targetVersion++), language: language);
        });

        var changes = 0;
        async Task ChangeInstanceAsync()
        {
            await using var db = await host.ContextAsync();
            (await db.ExternalServices.SingleAsync(s => s.Id == id, Ct)).Name = $"Other {++changes}";
            await db.SaveChangesAsync(Ct);
            race.BeforeTransaction(ChangeInstanceAsync);
        }
        race.BeforeTransaction(ChangeInstanceAsync);
        await AssertRefusedAsync(HttpStatusCode.Conflict, "item.conflict", german, english,
            language => host.SendAsync(HttpMethod.Put, $"/integrations/arr/{id}", Instance("http://other.test"), language: language));

        // Three tries per request, each beaten by another change.
        Assert.Equal(6, changes);
        await using var context = await host.ContextAsync();
        var stored = await context.ExternalServices.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(("Other 6", "http://radarr.test"), (stored.Name, stored.BaseUrl));
        Assert.Equal("Other en", (await context.ExternalServiceTargets.AsNoTracking().SingleAsync(Ct)).Name);
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Cleanup;

/// <summary>
/// Server-localized <c>detail</c> of the cleanup, trash and keep problems (VIEWS.md 9.3, D173): site keys with arguments and
/// default texts in German and English by <c>User.Locale</c> (which wins over <c>Accept-Language</c>) and by
/// <c>Accept-Language</c>; the English <c>title</c> and the rule extensions (<c>path</c>, <c>libraries</c>) stay. SQLite
/// only: the texts do not depend on the provider.
/// </summary>
public sealed class CleanupProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Problem(HttpStatusCode Status, string Code, string Title, string? Detail, JsonElement Body);

    private static async Task<Problem> SendAsync(ItemHost host, HttpMethod method, string url, string language, object? body = null, Guid? userId = null)
    {
        var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body, options: ItemHost.Json) };
        request.Headers.Authorization = userId is { } id ? TestAuth.User(id) : TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        var response = await host.Client.SendAsync(request, Ct);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
        return new Problem(response.StatusCode, root.GetProperty("code").GetString()!, root.GetProperty("title").GetString()!,
            root.TryGetProperty("detail", out var detail) ? detail.GetString() : null, root);
    }

    private static async Task SetLocaleAsync(ItemHost host, Guid userId, string? locale)
    {
        await using var db = await host.ContextAsync();
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, locale), Ct);
    }

    private static CleanupRuleInput Rule(Guid library, string name, CleanupAction action = CleanupAction.NotifyOnly, CleanupConditionNode? conditions = null) =>
        new(Name: name, Scope: CleanupScope.Movie, Action: action, LibraryIds: [library], Conditions: conditions ?? And(AddedOver(30)));

    [Fact]
    public async Task A_site_key_with_an_argument_follows_the_user_locale_before_the_header()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var movies = await host.CreateLibraryAsync("Filme", ItemHost.Movies, host.Folder("movies"));
        var tooLong = Rule(movies.Id, new string('x', CleanupRule.MaxNameLength + 1));

        await SetLocaleAsync(host, host.AdminId, "de");
        var german = await SendAsync(host, HttpMethod.Post, "/cleanup/rules", "en", tooLong);
        await SetLocaleAsync(host, host.AdminId, "en");
        var english = await SendAsync(host, HttpMethod.Post, "/cleanup/rules", "de", tooLong);

        Assert.Equal((HttpStatusCode.BadRequest, CleanupErrors.RuleNameInvalid, "The name needs 1 to 128 characters.",
            "Der Name der Regel braucht 1 bis 128 Zeichen. Gib einen passenden Namen ein."), (german.Status, german.Code, german.Title, german.Detail));
        Assert.Equal("The rule name needs 1 to 128 characters. Enter a fitting name.", english.Detail);
    }

    [Fact]
    public async Task A_site_key_with_an_argument_follows_the_header_without_a_user_locale()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var movies = await host.CreateLibraryAsync("Filme", ItemHost.Movies, host.Folder("movies"));
        await host.CreateRuleAsync(Rule(movies.Id, "Alte Filme"));

        var german = await SendAsync(host, HttpMethod.Post, "/cleanup/rules", "de-DE,en;q=0.5", Rule(movies.Id, "ALTE FILME"));
        var english = await SendAsync(host, HttpMethod.Post, "/cleanup/rules", "en-GB", Rule(movies.Id, "alte filme"));

        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RuleNameTaken, "Another rule has this name.",
            "Eine andere Lösch-Regel heißt schon „ALTE FILME“. Wähl einen anderen Namen."), (german.Status, german.Code, german.Title, german.Detail));
        Assert.Equal("Another cleanup rule is already called “alte filme”. Choose another name.", english.Detail);
    }

    [Fact]
    public async Task A_default_text_follows_the_header_and_the_user_locale()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var url = $"/cleanup/rules/{Guid.CreateVersion7()}";

        var byHeaderGerman = await SendAsync(host, HttpMethod.Get, url, "de");
        var byHeaderEnglish = await SendAsync(host, HttpMethod.Get, url, "en");
        await SetLocaleAsync(host, host.AdminId, "de");
        var byLocaleGerman = await SendAsync(host, HttpMethod.Get, url, "en");

        Assert.Equal((HttpStatusCode.NotFound, CleanupErrors.RuleNotFound, "The rule does not exist.", "Diese Lösch-Regel gibt es nicht. Lade die Seite neu."),
            (byHeaderGerman.Status, byHeaderGerman.Code, byHeaderGerman.Title, byHeaderGerman.Detail));
        Assert.Equal("This cleanup rule does not exist. Reload the page.", byHeaderEnglish.Detail);
        Assert.Equal("Diese Lösch-Regel gibt es nicht. Lade die Seite neu.", byLocaleGerman.Detail);
    }

    [Fact]
    public async Task A_condition_problem_keeps_its_path_and_names_the_field_and_its_allowed_values()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var movies = await host.CreateLibraryAsync("Filme", ItemHost.Movies, host.Folder("movies"));

        var op = await SendAsync(host, HttpMethod.Post, "/cleanup/rules", "de",
            Rule(movies.Id, "A", conditions: And(AddedOver(1), Leaf(CleanupConditionFields.AddedDaysAgo, CleanupConditionOps.Equal, 3))));
        var number = await SendAsync(host, HttpMethod.Post, "/cleanup/rules", "en",
            Rule(movies.Id, "B", conditions: And(Leaf(CleanupConditionFields.AddedDaysAgo, CleanupConditionOps.Greater, CleanupConditions.MaxNumber + 1))));
        var topLevel = await SendAsync(host, HttpMethod.Post, "/cleanup/rules", "en",
            Rule(movies.Id, "C", conditions: And(Or(AddedOver(1), Leaf(CleanupConditionFields.Tag, CleanupConditionOps.NotIn, new[] { "archiv" })))));

        Assert.Equal((HttpStatusCode.BadRequest, CleanupErrors.RuleConditionInvalid, "children[1].op",
            "Das Feld „addedDaysAgo“ kennt die Operatoren >, <. Wähl einen davon."),
            (op.Status, op.Code, op.Body.GetProperty("path").GetString(), op.Detail));
        Assert.Equal(("children[0].value", "The field “addedDaysAgo” takes a number from 0 to 1000000. Enter a number in this range."),
            (number.Body.GetProperty("path").GetString(), number.Detail));
        Assert.Equal(("children[0].children[1]",
            "Exclusions by tag or collection and the free space trigger belong on the top level, where all conditions must apply. Move the condition there."),
            (topLevel.Body.GetProperty("path").GetString(), topLevel.Detail));
    }

    [Fact]
    public async Task Arming_names_the_libraries_without_a_history_baseline_and_keeps_their_ids()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var movies = await host.CreateLibraryAsync("Filme", ItemHost.Movies, host.Folder("movies"));
        var more = await host.CreateLibraryAsync("Mehr Filme", ItemHost.Movies, host.Folder("more"));
        var one = await host.CreateRuleAsync(Rule(movies.Id, "Gesehen", conditions: And(WatchedByAll())));
        var two = await host.CreateRuleAsync(Rule(movies.Id, "Beide", conditions: And(WatchedByAll())) with { LibraryIds = [movies.Id, more.Id] });

        var german = await SendAsync(host, HttpMethod.Post, $"/cleanup/rules/{one.Id}/arm", "de");
        var english = await SendAsync(host, HttpMethod.Post, $"/cleanup/rules/{two.Id}/arm", "en");

        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RuleHistoryBaselineMissing,
            "Die Bibliothek „Filme“ hat noch keine Historien-Basis, und die Regel hat Bedingungen zur Wiedergabe-Historie. Importier die Historie oder bestätige, dass es keine gibt."),
            (german.Status, german.Code, german.Detail));
        Assert.Equal([movies.Id.ToString("D")], german.Body.GetProperty("libraries").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(
            "The libraries “Filme, Mehr Filme” have no history baseline yet, and the rule has watch history conditions. Import the watch history or confirm that there is none.",
            english.Detail);
    }

    [Fact]
    public async Task An_arm_refusal_of_an_action_has_the_site_key_of_that_action()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var folder = host.Folder("gone");
        var movies = await host.CreateLibraryAsync("Filme", ItemHost.Movies, folder);
        var delete = await host.CreateRuleAsync(Rule(movies.Id, "Löschen", CleanupAction.DeleteFiles));
        var trash = await host.CreateRuleAsync(Rule(movies.Id, "Papierkorb", CleanupAction.MoveToTrash));
        Directory.Delete(folder, recursive: true);

        var german = await SendAsync(host, HttpMethod.Post, $"/cleanup/rules/{delete.Id}/arm", "de");
        var english = await SendAsync(host, HttpMethod.Post, $"/cleanup/rules/{trash.Id}/arm", "en");

        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.MountMissing, "The action DeleteFiles cannot be armed for this rule.",
            "Ein Bibliotheksordner der Regel fehlt oder ist nicht eingebunden, deshalb lassen sich seine Dateien nicht löschen. Prüf die Einbindungen des Servers."),
            (german.Status, german.Code, german.Title, german.Detail));
        Assert.Equal((CleanupErrors.MountMissing,
            "A library folder of the rule is missing or not mounted, so its files cannot be moved to the trash. Check the mounts of the server."),
            (english.Code, english.Detail));
    }

    [Fact]
    public async Task The_rule_version_conflict_and_the_candidate_state_have_cleanup_site_keys()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var movies = await host.CreateLibraryAsync("Filme", ItemHost.Movies, host.Folder("movies"));
        var rule = await host.CreateRuleAsync(Rule(movies.Id, "Alt"));

        var conflict = await SendAsync(host, HttpMethod.Put, $"/cleanup/rules/{rule.Id}", "de", new CleanupRuleInput(GraceDays: 3, Version: rule.Version + 5));
        var state = await SendAsync(host, HttpMethod.Get, "/cleanup/candidates?state=gone", "en");

        Assert.Equal((HttpStatusCode.Conflict, "item.conflict", "Die Regel wurde inzwischen geändert. Lade sie neu und versuch es noch einmal."),
            (conflict.Status, conflict.Code, conflict.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid",
            "Candidates have the states pending, kept, released, executing, deleted, failed. Choose one of them."), (state.Status, state.Code, state.Detail));
    }

    [Fact]
    public async Task Keep_problems_name_the_quota_and_the_note_limit_for_the_user()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var movies = await host.CreateLibraryAsync("Filme", ItemHost.Movies, host.Folder("movies"));
        var user = await host.AddActiveUserAsync(movies.Id);
        await using (var db = await host.ContextAsync())
            await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(s => s.SetProperty(u => u.MaxKeepMarks, 1), Ct);
        var films = await host.AddMoviesAsync(movies.Id, 2);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Post, $"/items/{films[0].Id}/keep", new { }, userId: user)).StatusCode);

        var quota = await SendAsync(host, HttpMethod.Post, $"/items/{films[1].Id}/keep", "de", new { }, user);
        await SetLocaleAsync(host, user, "en");
        var note = await SendAsync(host, HttpMethod.Post, $"/items/{films[1].Id}/keep", "de", new { reason = new string('n', KeepMark.MaxReasonLength + 1) }, user);
        var locked = await SendAsync(host, HttpMethod.Post, $"/items/{films[1].Id}/keep", "de", new { locked = true }, user);

        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.KeepQuotaExceeded, "The keep quota is used up.",
            "Du darfst höchstens 1 Titel gleichzeitig behalten. Hör zuerst auf, einen anderen Titel zu behalten."), (quota.Status, quota.Code, quota.Title, quota.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "The note has at most 500 characters. Shorten the note."), (note.Status, note.Code, note.Detail));
        Assert.Equal((HttpStatusCode.Forbidden, CleanupErrors.KeepAdminOnly, "Only admins set or remove the admin lock. Keep the title for yourself instead."),
            (locked.Status, locked.Code, locked.Detail));
    }

    [Fact]
    public async Task Removing_a_missing_admin_lock_and_purging_a_protected_title_say_so()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var movies = await host.CreateLibraryAsync("Filme", ItemHost.Movies, host.Folder("movies"));
        var shown = await host.AddItemAsync(movies.Id, VideoKinds.Movie, "Da");
        var film = await host.AddItemAsync(movies.Id, VideoKinds.Movie, "Film", removedAt: DateTimeOffset.UtcNow.AddDays(-1));

        var noLock = await SendAsync(host, HttpMethod.Delete, $"/items/{shown.Id}/keep?locked=true", "en");
        await using (var db = await host.ContextAsync())
        {
            db.KeepMarks.Add(new KeepMark { ItemId = film.Id, UserId = host.AdminId, Locked = true, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }
        var german = await SendAsync(host, HttpMethod.Delete, $"/items/{film.Id}?purge=true", "de");
        var english = await SendAsync(host, HttpMethod.Delete, $"/items/{film.Id}?purge=true", "en");

        Assert.Equal((HttpStatusCode.NotFound, CleanupErrors.KeepNotFound, "This title has no admin lock. Reload the page."), (noLock.Status, noLock.Code, noLock.Detail));
        Assert.Equal((HttpStatusCode.Conflict, "item.protected", "Ein Admin-Schutz liegt auf diesem Titel oder einem Teil davon. Entferne zuerst den Admin-Schutz."),
            (german.Status, german.Code, german.Detail));
        Assert.Equal("An admin lock protects this title or one of its parts. Remove the admin lock first.", english.Detail);
    }

    [Fact]
    public async Task Run_and_trash_defaults_follow_the_header()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);

        var run = await SendAsync(host, HttpMethod.Post, $"/cleanup/runs/{Guid.CreateVersion7()}/approve", "de");
        var trash = await SendAsync(host, HttpMethod.Post, $"/cleanup/trash/{Guid.CreateVersion7()}/restore", "en");
        var candidate = await SendAsync(host, HttpMethod.Get, $"/cleanup/candidates/{Guid.CreateVersion7()}", "de");

        Assert.Equal((HttpStatusCode.NotFound, CleanupErrors.RunNotFound, "Diesen Löschlauf gibt es nicht. Lade die Seite neu."), (run.Status, run.Code, run.Detail));
        Assert.Equal((HttpStatusCode.NotFound, CleanupErrors.TrashNotFound, "This trash entry or its file does not exist. Reload the page."),
            (trash.Status, trash.Code, trash.Detail));
        Assert.Equal((HttpStatusCode.NotFound, CleanupErrors.CandidateNotFound, "Diesen Lösch-Kandidaten gibt es nicht. Lade die Seite neu."),
            (candidate.Status, candidate.Code, candidate.Detail));
    }
}

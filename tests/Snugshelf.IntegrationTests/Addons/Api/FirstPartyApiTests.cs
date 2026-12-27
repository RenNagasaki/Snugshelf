using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Tests.Addons.Packages;
using static Snugshelf.IntegrationTests.Addons.Api.AddonApiHost;

namespace Snugshelf.IntegrationTests.Addons.Api;

/// <summary>
/// The admin API for first-party addons (work package scope item 8 of <c>m8-first-party-packaging</c>): remove, undo,
/// confirm and delete data refused with 409 <c>addon.first_party</c> before the password, delete data allowed for a
/// retired row (its kept folder goes with the data), enable and disable unchanged, <c>firstParty</c> and the manifest of an
/// unloaded row in <c>GET /addons</c>. Rows are seeded after the host start, so the start step never sees them. Both providers.
/// </summary>
public sealed class FirstPartyApiTests(PostgresFixture postgres)
{
    private const string FirstPartyId = "snugshelf.fixture";
    private const string TextEn = "This addon is built into Snugshelf. You can only disable it.";
    private const string TextDe = "Dieses Addon ist in Snugshelf eingebaut. Du kannst es nur deaktivieren.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class StaticBundle(FirstPartyBundleContents contents) : IFirstPartyBundle
    {
        public Task<FirstPartyBundleContents> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(contents);
    }

    private static Action<IServiceCollection> BundleNaming(params string[] addonIds) => services =>
        services.Replace(ServiceDescriptor.Singleton<IFirstPartyBundle>(new StaticBundle(new FirstPartyBundleContents(
            TestPackages.TrustedKey(TestPackages.Key(41)), [],
            addonIds.Select(id => new FirstPartyInvalidFile($"{id}-copy.snugaddon", id, $"The id '{id}' appears in more than one bundled package."))))));

    private static async Task<(HttpStatusCode Status, string? Code, string? AddonId, string? Detail)> RefusalAsync(AddonApiHost h, HttpMethod method,
        string path, object? body = null, string? language = null)
    {
        using var request = new HttpRequestMessage(method, Base + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", h.AdminToken);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        if (language is not null)
            request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await h.Host.Client.SendAsync(request, Ct);
        var json = await JsonAsync(response);
        string? Read(string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return (response.StatusCode, Read("code"), Read("addonId"), Read("detail"));
    }

    /// <summary>The version folder <c>1.0.0</c> of <paramref name="addonId"/> with a valid manifest whose source is <paramref name="source"/>.</summary>
    private static string AddVersionFolder(AddonApiHost h, string addonId, string source = "https://example.org/first-party")
    {
        var folder = h.VersionFolder(addonId, "1.0.0");
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        Directory.Move(h.Source("1.0.0", addonId, m => m["source"] = source), folder);
        return folder;
    }

    private static async Task<Job> FinishedJobAsync(AddonApiHost h, Guid id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var job = await h.JobAsync(id);
            if (job.State is JobState.Succeeded or JobState.Failed or JobState.Interrupted || DateTime.UtcNow > deadline)
                return job;
            await Task.Delay(20, Ct);
        }
    }

    private static (HttpStatusCode, string?, string?) Three((HttpStatusCode Status, string? Code, string? AddonId, string? Detail) r) => (r.Status, r.Code, r.AddonId);

    private static (HttpStatusCode, string?) Two((HttpStatusCode Status, string? Code, string? AddonId, string? Detail) r) => (r.Status, r.Code);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Remove_undo_and_confirm_of_a_first_party_addon_answer_409_in_both_languages_and_change_nothing(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.AddStateAsync(FirstPartyId, AddonStatus.AwaitingConfirmation, r =>
        {
            r.UnsignedConfirmed = false;
            r.PendingVersion = "1.1.0";
            r.PendingContentDigest = new string('d', 64);
        });
        var before = (await h.StateAsync(FirstPartyId))!.UpdatedAt;

        var removed = await RefusalAsync(h, HttpMethod.Delete, $"/{FirstPartyId}");
        var undone = await RefusalAsync(h, HttpMethod.Delete, $"/{FirstPartyId}/removal", language: "de");
        var confirmed = await RefusalAsync(h, HttpMethod.Post, $"/{FirstPartyId}/confirm", new { password = Password }, "de");

        Assert.Equal((HttpStatusCode.Conflict, "addon.first_party", FirstPartyId, TextEn), removed);
        Assert.Equal((HttpStatusCode.Conflict, "addon.first_party", FirstPartyId, TextDe), undone);
        Assert.Equal((HttpStatusCode.Conflict, "addon.first_party", FirstPartyId, TextDe), confirmed);
        var row = await h.StateAsync(FirstPartyId);
        Assert.Equal((AddonStatus.AwaitingConfirmation, false, false, "1.1.0", before),
            (row!.Status, row.RemovePending, row.UnsignedConfirmed, row.PendingVersion, row.UpdatedAt));
        Assert.Empty(await h.AuditsAsync(SecurityAuditKind.AddonRemoved));
        Assert.Empty(await h.AuditsAsync(SecurityAuditKind.AddonUnsignedConfirmed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_first_party_refusal_comes_after_the_404_and_before_the_password_which_it_never_counts(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.AddStateAsync(FirstPartyId, AddonStatus.AwaitingConfirmation, r => r.UnsignedConfirmed = false);
        await h.AddStateAsync(status: AddonStatus.AwaitingConfirmation, change: r => r.UnsignedConfirmed = false);
        var wrong = new { password = "wrong horse" };

        Assert.Equal((HttpStatusCode.NotFound, "addon.not_found", "snugshelf.unknown"),
            Three(await RefusalAsync(h, HttpMethod.Post, "/snugshelf.unknown/confirm", wrong)));
        Assert.Equal((HttpStatusCode.NotFound, "addon.not_found", "snugshelf.unknown"),
            Three(await RefusalAsync(h, HttpMethod.Post, "/snugshelf.unknown/delete-data", wrong)));
        Assert.Equal((HttpStatusCode.NotFound, "addon.not_found", "snugshelf.unknown"),
            Three(await RefusalAsync(h, HttpMethod.Delete, "/snugshelf.unknown")));
        for (var i = 0; i <= FailedAttemptThrottle.FreeAttempts; i++)
        {
            Assert.Equal((HttpStatusCode.Conflict, "addon.first_party"), Two(await RefusalAsync(h, HttpMethod.Post, $"/{FirstPartyId}/confirm", wrong)));
            Assert.Equal((HttpStatusCode.Conflict, "addon.first_party"), Two(await RefusalAsync(h, HttpMethod.Post, $"/{FirstPartyId}/delete-data", wrong)));
        }
        Assert.Equal((HttpStatusCode.Conflict, "addon.first_party"), Two(await RefusalAsync(h, HttpMethod.Post, $"/{FirstPartyId}/confirm", new { })));

        Assert.Equal((HttpStatusCode.Forbidden, ProblemCodes.InvalidCredentials), Two(await RefusalAsync(h, HttpMethod.Post, $"/{AddonId}/confirm", wrong)));
        Assert.Equal(HttpStatusCode.OK, (await h.PostAsync($"/{AddonId}/confirm", new { password = Password })).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_data_runs_for_a_retired_first_party_addon_only(DatabaseKind kind)
    {
        var gate = new GateJobHandler(JobKinds.AddonDeleteData);
        await using var h = await StartAsync(kind, postgres, s =>
        {
            ReplaceHandler(s, gate);
            BundleNaming("snugshelf.named")(s);
        });
        var retired = await h.AddStateAsync("snugshelf.retired", AddonStatus.Missing, r => r.Reason = "The image no longer ships this addon.");
        await h.AddStateAsync("snugshelf.named", AddonStatus.Missing);
        await h.AddStateAsync(FirstPartyId, AddonStatus.Disabled, r => r.Enabled = false);
        AddVersionFolder(h, "snugshelf.named");
        AddVersionFolder(h, FirstPartyId);
        var body = new { password = Password };

        Assert.Equal((HttpStatusCode.Conflict, "addon.first_party", "snugshelf.named"),
            Three(await RefusalAsync(h, HttpMethod.Post, "/snugshelf.named/delete-data", body)));
        Assert.Equal((HttpStatusCode.Conflict, "addon.first_party", FirstPartyId),
            Three(await RefusalAsync(h, HttpMethod.Post, $"/{FirstPartyId}/delete-data", body)));
        await using (var db = await h.Host.DbAsync(Ct))
            Assert.False(db.Jobs.Any(j => j.Kind == JobKinds.AddonDeleteData));

        using var accepted = await h.PostAsync("/snugshelf.retired/delete-data", body);

        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var job = await h.JobAsync((await JsonAsync(accepted)).GetProperty("jobId").GetGuid());
        Assert.Equal((JobKinds.AddonDeleteData, (Guid?)retired.Id), (job.Kind, job.TargetId));
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        gate.Release.SetResult();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_data_of_a_retired_first_party_addon_deletes_its_rows_and_its_kept_folder(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.AddStateAsync("snugshelf.retired", AddonStatus.Missing, r => r.Reason = "The image no longer ships this addon.");
        AddVersionFolder(h, "snugshelf.retired");
        await using (var db = await h.Host.DbAsync(Ct))
        {
            db.AddonData.Add(AddonData.Create("snugshelf.retired", AddonDataScope.Global, "k", "1", h.Host.Clock.GetUtcNow()));
            await db.SaveChangesAsync(Ct);
        }

        using var accepted = await h.PostAsync("/snugshelf.retired/delete-data", new { password = Password });

        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var job = await FinishedJobAsync(h, (await JsonAsync(accepted)).GetProperty("jobId").GetGuid());
        Assert.Equal((JobState.Succeeded, (string?)null), (job.State, job.Error));
        Assert.False(Directory.Exists(Path.Combine(h.AddonsRoot, "snugshelf.retired")));
        Assert.Null(await h.StateAsync("snugshelf.retired"));
        await using (var db = await h.Host.DbAsync(Ct))
            Assert.False(db.AddonData.Any(d => d.AddonId == "snugshelf.retired"));
        var detail = System.Text.Json.Nodes.JsonNode.Parse(Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonDataDeleted)).Detail)!;
        Assert.Equal(("snugshelf.retired", true, 1), ((string?)detail["addonId"], (bool?)detail["complete"], (int?)detail["counts"]!["addon-data"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_list_shows_the_manifest_of_an_unloaded_first_party_addon_from_its_folder(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.AddStateAsync("snugshelf.retired", AddonStatus.Missing);
        AddVersionFolder(h, "snugshelf.retired", "https://example.org/retired");

        var (listed, _) = await h.ListedAsync("snugshelf.retired");

        Assert.Equal(("https://example.org/retired", ">=1.0 <2", true),
            (listed.GetProperty("source").GetString(), listed.GetProperty("contract").GetString(), listed.GetProperty("firstParty").GetBoolean()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_first_party_addon_is_disabled_and_enabled_and_listed_as_first_party(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.AddStateAsync(FirstPartyId);
        await h.AddStateAsync();

        using var disabled = await h.PutAsync($"/{FirstPartyId}/enabled", new { enabled = false });

        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        var view = await JsonAsync(disabled);
        Assert.Equal((false, true), (view.GetProperty("enabled").GetBoolean(), view.GetProperty("firstParty").GetBoolean()));
        Assert.False((await h.StateAsync(FirstPartyId))!.Enabled);
        Assert.Equal(FirstPartyId, (string?)System.Text.Json.Nodes.JsonNode.Parse(Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonDisabled)).Detail)!["addonId"]);

        using var enabled = await h.PutAsync($"/{FirstPartyId}/enabled", new { enabled = true });

        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        Assert.True((await h.StateAsync(FirstPartyId))!.Enabled);
        Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonEnabled));
        var (firstParty, _) = await h.ListedAsync(FirstPartyId);
        var (thirdParty, _) = await h.ListedAsync();
        Assert.Equal((true, false), (firstParty.GetProperty("firstParty").GetBoolean(), thirdParty.GetProperty("firstParty").GetBoolean()));
    }
}

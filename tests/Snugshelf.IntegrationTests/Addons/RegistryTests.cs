using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Api;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The registries with the Full fixture loaded (plan <c>m8-addon-loader</c> T4, criterion "Registries"): every
/// contribution reaches the core extension point it registers on. Both providers.
/// </summary>
public sealed class RegistryTests(PostgresFixture postgres)
{
    private const string Full = "org.example.full";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Queued(Guid JobId);

    private sealed record LockView(string Key, int Rank);

    private sealed record SettingsView(string Greeting, int Limit);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_job_runs_through_its_handler_and_a_requested_failure_carries_the_prefixed_code(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);

        var ok = await host.ReadAsync<Queued>(await host.FullAsync(HttpMethod.Post, "jobs", new { fail = false }), HttpStatusCode.Accepted);
        var succeeded = await host.WaitForJobAsync(ok.JobId);
        var failing = await host.ReadAsync<Queued>(await host.FullAsync(HttpMethod.Post, "jobs", new { fail = true }), HttpStatusCode.Accepted);
        var failed = await host.WaitForJobAsync(failing.JobId, JobState.Failed);

        Assert.Equal(("org.example.full:work", """{"runs":1}"""), (succeeded.Kind, succeeded.Result));
        Assert.Equal(("org.example.full:work", "org.example.full.requested"), (failed.Kind, failed.Error));
        Assert.Equal(1, (await host.CountersAsync())["job"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_timer_runs_once_per_interval_and_once_after_a_clock_jump(DatabaseKind kind)
    {
        var clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await using var host = await AddonFixtures.StartAsync(db, s => s.AddSingleton<TimeProvider>(clock));

        var beforeFirst = await host.CountersAsync();
        clock.Advance(TimeSpan.FromMinutes(1));
        var first = await host.WaitForCounterAsync("timer", 1);
        clock.Advance(TimeSpan.FromSeconds(59));
        var notYet = (await host.CountersAsync()).GetValueOrDefault("timer");
        clock.Advance(TimeSpan.FromSeconds(1));
        var second = await host.WaitForCounterAsync("timer", 2);
        clock.Advance(TimeSpan.FromHours(3));
        var afterJump = await host.WaitForCounterAsync("timer", 3);
        clock.Advance(TimeSpan.FromSeconds(59));
        var noCatchUp = (await host.CountersAsync()).GetValueOrDefault("timer");
        clock.Advance(TimeSpan.FromSeconds(1));
        var next = await host.WaitForCounterAsync("timer", 4);

        Assert.Equal((0, 1, 1, 2, 3, 3, 4), (beforeFirst.GetValueOrDefault("timer"), first, notYet, second, afterJump, noCatchUp, next));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_lock_key_orders_after_every_core_key_and_an_unregistered_addon_key_is_refused(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var locks = host.Host.Services.GetRequiredService<IJobLock>();
        var id = Guid.CreateVersion7();
        string[] core =
        [
            JobLockKeys.Backup, JobLockKeys.CleanupRun, JobLockKeys.ImportRematch, JobLockKeys.Trash, JobLockKeys.Keys, JobLockKeys.AdminSet,
            JobLockKeys.Scan(id), JobLockKeys.Channel(id), JobLockKeys.ImportSource(id), JobLockKeys.MediaRequestUser(id),
            JobLockKeys.RequestTitle(DiscoverKind.Movie, Snugshelf.Core.Catalogue.CatalogueId.Parse("tmdb:603")),
            JobLockKeys.RequestSend(id, Snugshelf.Core.Catalogue.CatalogueId.Parse("tmdb:603")),
        ];

        var registered = await host.ReadAsync<LockView>(await host.FullAsync(HttpMethod.Get, "locks"));
        var taken = await host.ReadAsync<LockView>(await host.FullAsync(HttpMethod.Post, "locks/batch-1"));
        await using (await locks.AcquireAsync(registered.Key, Ct))
        {
        }

        Assert.Equal(new LockView("addon:150:org.example.full:work-lock", 150), registered);
        Assert.Equal("addon:150:org.example.full:work-lock:batch-1", taken.Key);
        Assert.All(core, key => Assert.True(JobLockKeys.Compare(key, registered.Key) < 0, key));
        await Assert.ThrowsAsync<ArgumentException>(() => locks.AcquireAsync("addon:150:org.example.full:other-lock", Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => locks.AcquireAsync("addon:151:org.example.full:work-lock", Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => locks.AcquireAsync("addon:150:org.example.other:work-lock", Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_client_event_reaches_exactly_the_subscribers_its_rule_allows(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var target = await host.AddUserAsync();
        var bystander = await host.AddUserAsync();
        using var admin = await EventsAsync(host, TestAuth.Admin(host.AdminId));
        using var targetEvents = await EventsAsync(host, TestAuth.User(target));
        using var bystanderEvents = await EventsAsync(host, TestAuth.User(bystander));

        Assert.Equal(HttpStatusCode.NoContent, (await host.FullAsync(HttpMethod.Post, "events", new { targetUserId = target })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.FullAsync(HttpMethod.Post, "events", new { @throw = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.FullAsync(HttpMethod.Post, "events", new { targetUserId = bystander })).StatusCode);

        Assert.Equal([target, bystander], [await TargetAsync(admin), await TargetAsync(admin)]);
        Assert.Equal(target, await TargetAsync(targetEvents));
        Assert.Equal(bystander, await TargetAsync(bystanderEvents));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_audit_kind_is_stored_with_the_addon_id(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);

        Assert.Equal(HttpStatusCode.NoContent, (await host.FullAsync(HttpMethod.Post, "audit")).StatusCode);

        await using var context = await host.ContextAsync();
        var kindText = SecurityAuditKind.From("org.example.full:checked");
        var entry = await context.SecurityAudits.AsNoTracking().SingleAsync(a => a.Kind == kindText, Ct);
        Assert.Equal(("org.example.full:checked", host.AdminId, """{"via":"endpoint"}"""), (entry.Kind.ToString(), entry.UserId, entry.Detail));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_setting_comes_from_settings_json_and_the_environment_overrides_it_by_the_dotted_id(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        var file = Path.Combine(db.Root, "config", SnugshelfConfiguration.SettingsFileName);
        await File.WriteAllTextAsync(file, """{ "Addons": { "org.example.full": { "greeting": "from the file", "limit": 20 } } }""", Ct);
        var prefix = $"SNUGSHELF_TEST_{Guid.NewGuid():N}__";
        var variable = prefix + "Addons__org.example.full__greeting";
        Environment.SetEnvironmentVariable(variable, "from the environment");
        SettingsView fromFile, fromEnvironment;
        try
        {
            fromFile = await SettingsAsync(db, s => s.AddSingleton<IConfiguration>(Sources(db, file, environmentPrefix: null)));
            fromEnvironment = await SettingsAsync(db, s => s.AddSingleton<IConfiguration>(Sources(db, file, prefix)));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
        await using var defaults = await AddonFixtures.StartAsync(db);
        var fromDefaults = await defaults.ReadAsync<SettingsView>(await defaults.FullAsync(HttpMethod.Get, "settings"));

        Assert.Equal(new SettingsView("from the file", 20), fromFile);
        Assert.Equal(new SettingsView("from the environment", 20), fromEnvironment);
        Assert.Equal(new SettingsView("hello", 10), fromDefaults);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_home_hub_appears_with_its_title_for_a_viewer_who_sees_its_items_only(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie");
        var outsider = await host.AddUserAsync();

        var german = await HomeAsync(host, TestAuth.Admin(host.AdminId), "de-DE,de;q=0.9,en;q=0.5");
        var english = await HomeAsync(host, TestAuth.Admin(host.AdminId), null);
        var hidden = await HomeAsync(host, TestAuth.User(outsider), "en");

        var hub = Assert.Single(german, h => h.Key == "org.example.full:newest");
        Assert.Equal("Neu aus Full", hub.Title);
        Assert.Equal([movie.Id], hub.Items.Select(i => i.Id));
        Assert.Equal("Newest from Full", Assert.Single(english, h => h.Key == "org.example.full:newest").Title);
        Assert.DoesNotContain(hidden, h => h.Key == "org.example.full:newest");
        Assert.All(german.Where(h => h.Key != "org.example.full:newest"), h => Assert.Null(h.Title));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_or_degraded_health_check_keeps_ready_at_200_with_Degraded(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);

        var healthy = await ReadyAsync(host);
        await host.SwitchAsync("health-throws");
        var throwing = await ReadyAsync(host);
        await host.SwitchAsync("health-throws", on: false);
        await host.SwitchAsync("health-degraded");
        var degraded = await ReadyAsync(host);

        Assert.Equal((HttpStatusCode.OK, "Healthy"), healthy);
        Assert.Equal((HttpStatusCode.OK, "Degraded"), throwing);
        Assert.Equal((HttpStatusCode.OK, "Degraded"), degraded);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_start_up_step_runs_once_in_the_addon_slot_after_the_module_slots(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);

        var messages = host.Host.Messages;
        var addonSlot = messages.IndexOf("Startup step 20: \"addons\"", StringComparison.Ordinal);
        var lastModuleSlot = messages.LastIndexOf("Startup step 12:", StringComparison.Ordinal);
        var setup = messages.IndexOf("first-time setup token", StringComparison.Ordinal);

        Assert.Equal(1, (await host.CountersAsync())["startup"]);
        Assert.True(lastModuleSlot >= 0 && addonSlot > lastModuleSlot, messages);
        Assert.True(setup > addonSlot, messages);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_meter_is_named_with_the_addon_id(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var measured = new ConcurrentQueue<(string Meter, string Instrument, long Value)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name.StartsWith(Full, StringComparison.Ordinal))
                    l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) => measured.Enqueue((instrument.Meter.Name, instrument.Name, value)));
        listener.Start();

        Assert.Equal(HttpStatusCode.OK, (await host.FullAsync(HttpMethod.Get, "whoami")).StatusCode);

        Assert.Equal(["org.example.full.requests"], host.Host.Services.GetRequiredService<AddonRegistry>().Find(Full)!.MeterNames);
        Assert.Contains(("org.example.full.requests", "requests", 1L), measured);
    }

    internal static async Task<SseReader> EventsAsync(ItemHost host, System.Net.Http.Headers.AuthenticationHeaderValue auth)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        request.Headers.Authorization = auth;
        var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reader = new SseReader(await response.Content.ReadAsStreamAsync(Ct));
        Assert.Equal("connected", (await reader.ReadAsync(Ct)).Comment);
        return reader;
    }

    private static async Task<Guid> TargetAsync(SseReader reader)
    {
        var item = await reader.ReadEventAsync(Ct);
        // The throwing rule raises an admin notice, which reaches admin streams as its own event.
        while (item.Event == "notice")
            item = await reader.ReadEventAsync(Ct);
        Assert.Equal("org.example.full:ping", item.Event);
        return JsonDocument.Parse(item.Data!).RootElement.GetProperty("targetUserId").GetGuid();
    }

    private sealed record HubView(string Key, string? Title, IReadOnlyList<CardView> Items);

    private sealed record CardView(Guid Id);

    private sealed record HomeView(IReadOnlyList<HubView> Hubs);

    private static async Task<IReadOnlyList<HubView>> HomeAsync(ItemHost host, System.Net.Http.Headers.AuthenticationHeaderValue auth, string? language)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/home");
        request.Headers.Authorization = auth;
        if (language is not null)
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
        var response = await host.Client.SendAsync(request, Ct);
        return (await host.ReadAsync<HomeView>(response)).Hubs;
    }

    private static async Task<(HttpStatusCode, string)> ReadyAsync(ItemHost host)
    {
        var response = await host.Client.GetAsync("/health/ready", Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<SettingsView> SettingsAsync(TestDatabase db, Action<IServiceCollection> services)
    {
        var host = await AddonFixtures.StartAsync(db, services);
        try
        {
            return await host.ReadAsync<SettingsView>(await host.FullAsync(HttpMethod.Get, "settings"));
        }
        finally
        {
            await host.StopAsync();
        }
    }

    /// <summary>The host's configuration as the real host reads it: test settings, then <c>settings.json</c>, then the environment.</summary>
    private static IConfiguration Sources(TestDatabase db, string settingsFile, string? environmentPrefix)
    {
        var builder = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Paths:Config"] = Path.Combine(db.Root, "config"),
                ["Paths:Cache"] = Path.Combine(db.Root, "cache"),
                ["Paths:Transcode"] = Path.Combine(db.Root, "transcode"),
            })
            .AddInMemoryCollection(db.Settings())
            .AddJsonFile(settingsFile, optional: false, reloadOnChange: false);
        if (environmentPrefix is not null)
            builder.AddEnvironmentVariables(environmentPrefix);
        return builder.Build();
    }
}

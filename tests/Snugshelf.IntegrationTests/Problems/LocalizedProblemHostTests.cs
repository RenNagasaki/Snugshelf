using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Http;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Http;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Problems;

/// <summary>
/// Server-localized <c>detail</c> of framework and middleware problems on the real host (VIEWS.md 9.3, D173): routing 404,
/// 405, 415, binding 400, authorization 403, 401 without a token, 429 with <c>Retry-After</c> and the admin network 403, in
/// German and English by <c>User.Locale</c> or <c>Accept-Language</c>; the language falls back to the header when its read
/// fails; a 429 burst never reads the language; a site text never reaches the wire outside the problem writer. Both providers.
/// </summary>
public sealed class LocalizedProblemHostTests(PostgresFixture postgres)
{
    private const string ProbePath = "/problem-probe";
    private const string UntextedPath = "/untexted-probe";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Problem(HttpStatusCode Status, string? Code, string? Detail, JsonElement Body)
    {
        public string? RetryAfter { get; init; }
    }

    /// <summary>Counts every read of the request language and answers with <see cref="Read"/>.</summary>
    private sealed class LanguageReads
    {
        private int _count;

        public Func<CancellationToken, ValueTask<string>> Read { get; init; } = _ => ValueTask.FromResult("en");

        public int Count => Volatile.Read(ref _count);

        public ValueTask<string> GetAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _count);
            return Read(cancellationToken);
        }
    }

    private sealed class CountingLanguage(LanguageReads reads) : IRequestLanguage
    {
        public ValueTask<string> GetAsync(CancellationToken cancellationToken) => reads.GetAsync(cancellationToken);
    }

    /// <summary>A branch before the host pipeline answering a problem with a site text and a field (no endpoint has one before the area tasks).</summary>
    private sealed class ProbeFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Map(UntextedPath, branch => branch.Run(async context =>
            {
                try
                {
                    await ApiProblem.Create(StatusCodes.Status400BadRequest, "no.such_code", "Probe.").ExecuteAsync(context);
                }
                catch (InvalidOperationException e)
                {
                    context.Response.StatusCode = StatusCodes.Status200OK;
                    await context.Response.WriteAsJsonAsync(new { thrown = e.Message });
                }
            }));
            app.Map(ProbePath, branch => branch.Run(context => ApiProblem.Create(
                StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "Probe.",
                text: ProblemText.Of("problems.request.rate_limited.retry_after", ("seconds", 5)),
                fields: [new ProblemField("name", Literal: "Field literal.")]).ExecuteAsync(context)));
            next(app);
        };
    }

    private sealed class Rig(TestDatabase db, TestHost host) : IAsyncDisposable
    {
        public TestHost Host => host;

        public HttpClient Client { get; } = host.CreateClient();

        public async Task<Guid> AddUserAsync(UserRole role, string? locale)
        {
            await using var context = await host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);
            var name = "u" + Guid.NewGuid().ToString("N")[..8];
            var user = new User { Name = name, NameKey = User.NormalizeName(name), Role = role, Locale = locale, CreatedAt = DateTimeOffset.UtcNow };
            context.Users.Add(user);
            await context.SaveChangesAsync(Ct);
            return user.Id;
        }

        public async Task<Problem> SendAsync(HttpMethod method, string path, string? language = null, AuthenticationHeaderValue? auth = null,
            HttpContent? content = null, string? accept = null, IPAddress? address = null)
        {
            using var request = new HttpRequestMessage(method, path) { Content = content };
            if (language is not null)
                request.Headers.AcceptLanguage.ParseAdd(language);
            if (accept is not null)
                request.Headers.Accept.ParseAdd(accept);
            if (address is not null)
                ClientAddressFilter.SetOn(request, address);
            request.Headers.Authorization = auth;
            using var response = await Client.SendAsync(request, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            var body = JsonDocument.Parse(text).RootElement.Clone();
            string? Read(string name) => body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            return new Problem(response.StatusCode, Read("code"), Read("detail"), body) { RetryAfter = response.Headers.TryGetValues("Retry-After", out var values) ? values.Single() : null };
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await host.DisposeAsync();
            db.Dispose();
        }
    }

    private static async Task<Rig> StartAsync(DatabaseKind kind, PostgresFixture postgres, bool testAuth = true,
        Action<IServiceCollection>? services = null, params (string Key, string? Value)[] settings)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var host = await db.StartHostAsync(s =>
        {
            if (testAuth)
                s.AddTestAuth();
            s.AddSingleton<IStartupFilter>(new ProbeFilter());
            services?.Invoke(s);
        }, Ct, settings);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        return new Rig(db, host);
    }

    private static void UseLanguageReads(IServiceCollection services, LanguageReads reads)
    {
        services.AddSingleton(reads);
        services.AddScoped<IRequestLanguage>(sp => new CountingLanguage(sp.GetRequiredService<LanguageReads>()));
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Routing_404_and_405_carry_the_default_text_in_the_header_language(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres);

        Assert.Equal((HttpStatusCode.NotFound, "request.not_found", "Das gibt es nicht. Lade die Seite neu und versuch es noch einmal."),
            Short(await rig.SendAsync(HttpMethod.Get, "/api/v1/no-such-route", "de")));
        Assert.Equal((HttpStatusCode.NotFound, "request.not_found", "This could not be found. Reload the page and try again."),
            Short(await rig.SendAsync(HttpMethod.Get, "/api/v1/no-such-route", "en")));
        Assert.Equal((HttpStatusCode.MethodNotAllowed, "request.method_not_allowed", "Diese Aktion ist hier nicht möglich. Aktualisiere die App."),
            Short(await rig.SendAsync(HttpMethod.Delete, "/api/v1/system/info", "de")));
        Assert.Equal((HttpStatusCode.MethodNotAllowed, "request.method_not_allowed", "This action is not possible here. Update the app."),
            Short(await rig.SendAsync(HttpMethod.Delete, "/api/v1/system/info", "en")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Binding_400_and_415_follow_the_user_locale_over_the_header(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres);
        var german = await rig.AddUserAsync(UserRole.User, "de");
        var english = await rig.AddUserAsync(UserRole.User, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "Etwas an den Eingaben stimmt nicht. Prüf sie und versuch es noch einmal."),
            Short(await rig.SendAsync(HttpMethod.Put, "/api/v1/users/me/language", "en", TestAuth.User(german), Json("{"))));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "Something in the input is not right. Check it and try again."),
            Short(await rig.SendAsync(HttpMethod.Put, "/api/v1/users/me/language", "de", TestAuth.User(english), Json("{"))));
        Assert.Equal((HttpStatusCode.UnsupportedMediaType, "request.unsupported_media_type",
                "Dieses Format kann der Server nicht lesen. Wähl eine andere Datei oder aktualisiere die App."),
            Short(await rig.SendAsync(HttpMethod.Put, "/api/v1/users/me/language", "en", TestAuth.User(german), new StringContent("de", Encoding.UTF8, "text/plain"))));
        Assert.Equal((HttpStatusCode.UnsupportedMediaType, "request.unsupported_media_type",
                "The server cannot read this format. Choose another file or update the app."),
            Short(await rig.SendAsync(HttpMethod.Put, "/api/v1/users/me/language", "de", TestAuth.User(english), new StringContent("de", Encoding.UTF8, "text/plain"))));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Authorization_403_follows_the_user_locale(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres);
        var german = await rig.AddUserAsync(UserRole.User, "de");
        var unset = await rig.AddUserAsync(UserRole.User, null);

        Assert.Equal((HttpStatusCode.Forbidden, "auth.forbidden", "Das darfst du nicht. Frag einen Admin, wenn du es brauchst."),
            Short(await rig.SendAsync(HttpMethod.Get, "/api/v1/users", "en", TestAuth.User(german))));
        Assert.Equal((HttpStatusCode.Forbidden, "auth.forbidden", "You are not allowed to do this. Ask an admin if you need it."),
            Short(await rig.SendAsync(HttpMethod.Get, "/api/v1/users", "en", TestAuth.User(unset))));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_401_without_a_token_carries_the_default_text_of_the_real_handler(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres, testAuth: false);

        Assert.Equal((HttpStatusCode.Unauthorized, "auth.unauthorized", "Du bist nicht angemeldet. Melde dich an und versuch es noch einmal."),
            Short(await rig.SendAsync(HttpMethod.Get, "/api/v1/users/me", "de")));
        Assert.Equal((HttpStatusCode.Unauthorized, "auth.unauthorized", "You are not signed in. Sign in and try again."),
            Short(await rig.SendAsync(HttpMethod.Get, "/api/v1/users/me", "en")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_429_names_the_retry_after_seconds_in_the_header_language_and_a_burst_never_reads_the_language(DatabaseKind kind)
    {
        var reads = new LanguageReads();
        await using var rig = await StartAsync(kind, postgres, services: s =>
        {
            ClientAddressFilter.AddTo(s);
            s.Configure<RateLimitOptions>(o => o.Api.PermitLimit = 1);
            UseLanguageReads(s, reads);
        });
        var german = await rig.AddUserAsync(UserRole.User, "de");
        Assert.Equal(HttpStatusCode.OK, (await rig.SendAsync(HttpMethod.Get, "/api/v1/system/info", auth: TestAuth.User(german))).Status);
        var before = reads.Count;

        var rejected = new List<Problem>();
        for (var i = 0; i < 20; i++)
            rejected.Add(await rig.SendAsync(HttpMethod.Get, "/api/v1/system/info", i % 2 == 0 ? "de" : "en", TestAuth.User(german)));

        Assert.All(rejected, p => Assert.Equal((HttpStatusCode.TooManyRequests, "request.rate_limited"), (p.Status, p.Code)));
        foreach (var (problem, i) in rejected.Select((p, i) => (p, i)))
        {
            var seconds = int.Parse(problem.RetryAfter!, CultureInfo.InvariantCulture);
            Assert.InRange(seconds, 1, 60);
            Assert.Equal(i % 2 == 0
                    ? $"Zu viele Aufrufe in kurzer Zeit. Versuch es in {seconds} {(seconds == 1 ? "Sekunde" : "Sekunden")} noch einmal."
                    : $"Too many requests in a short time. Try again in {seconds} {(seconds == 1 ? "second" : "seconds")}.",
                problem.Detail);
        }
        Assert.Equal(before, reads.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_admin_network_403_reads_the_header_and_never_the_user_locale(DatabaseKind kind)
    {
        var reads = new LanguageReads { Read = _ => ValueTask.FromResult("de") };
        await using var rig = await StartAsync(kind, postgres, services: s =>
        {
            ClientAddressFilter.AddTo(s);
            UseLanguageReads(s, reads);
        }, settings: ("Admin:AllowedNetworks", "10.0.0.0/8"));
        var admin = await rig.AddUserAsync(UserRole.Admin, "de");
        var outside = IPAddress.Parse("203.0.113.9");

        Assert.Equal((HttpStatusCode.Forbidden, "auth.admin_network_denied",
                "Administration is not available from this network. Connect from an allowed network."),
            Short(await rig.SendAsync(HttpMethod.Get, "/api/v1/users", "en", TestAuth.Admin(admin), address: outside)));
        Assert.Equal((HttpStatusCode.Forbidden, "auth.admin_network_denied",
                "Die Verwaltung ist aus diesem Netzwerk nicht erreichbar. Verbinde dich aus einem erlaubten Netzwerk."),
            Short(await rig.SendAsync(HttpMethod.Get, "/api/v1/users", "de", TestAuth.Admin(admin), address: outside)));
        Assert.Equal(0, reads.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_language_read_answers_in_the_header_language_else_english(DatabaseKind kind)
    {
        var reads = new LanguageReads { Read = _ => throw new InvalidOperationException("The language read failed.") };
        await using var rig = await StartAsync(kind, postgres, services: s => UseLanguageReads(s, reads));

        Assert.Equal("Das gibt es nicht. Lade die Seite neu und versuch es noch einmal.",
            (await rig.SendAsync(HttpMethod.Get, "/api/v1/no-such-route", "de")).Detail);
        Assert.Equal("This could not be found. Reload the page and try again.",
            (await rig.SendAsync(HttpMethod.Get, "/api/v1/no-such-route")).Detail);
        Assert.Equal(2, reads.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_cancelled_language_read_answers_in_the_header_language(DatabaseKind kind)
    {
        var reads = new LanguageReads { Read = _ => ValueTask.FromCanceled<string>(new CancellationToken(canceled: true)) };
        await using var rig = await StartAsync(kind, postgres, services: s => UseLanguageReads(s, reads));

        Assert.Equal("Diese Aktion ist hier nicht möglich. Aktualisiere die App.",
            (await rig.SendAsync(HttpMethod.Delete, "/api/v1/system/info", "de")).Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_site_text_and_its_field_reach_the_wire_only_through_the_problem_writer(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres);

        var json = await rig.SendAsync(HttpMethod.Get, ProbePath, "de", accept: "application/json");
        Assert.Equal(("Zu viele Aufrufe in kurzer Zeit. Versuch es in 5 Sekunden noch einmal.", "Field literal."),
            (json.Detail, json.Body.GetProperty("errors").GetProperty("name").GetString()));

        var html = await rig.SendAsync(HttpMethod.Get, ProbePath, "de", accept: "text/html");
        Assert.Equal(HttpStatusCode.BadRequest, html.Status);
        Assert.Equal(["code", "status", "title", "type"], html.Body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(("request.invalid", "Probe."), (html.Code, html.Body.GetProperty("title").GetString()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Outside_production_a_core_code_without_a_text_throws_when_its_problem_is_written(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres, services: s => s.AddSingleton<IHostEnvironment>(
            new HostingEnvironment { EnvironmentName = Environments.Development, ApplicationName = "Snugshelf.Server" }));

        var answer = await rig.SendAsync(HttpMethod.Get, UntextedPath, "de");

        Assert.Equal((HttpStatusCode.OK, "No problem text for no.such_code"), (answer.Status, answer.Body.GetProperty("thrown").GetString()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task In_production_a_core_code_without_a_text_answers_the_generic_text_with_its_status(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, postgres);
        var check = rig.Host.Services.GetRequiredService<ProblemDetailCheck>();

        var german = await rig.SendAsync(HttpMethod.Get, UntextedPath, "de");
        var english = await rig.SendAsync(HttpMethod.Get, UntextedPath, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "no.such_code", "Der Server hat mit Fehler 400 geantwortet. Versuch es später noch einmal."), Short(german));
        Assert.Equal("The server answered with error 400. Try again later.", english.Detail);
        Assert.Equal(2, check.TakeViolations().Count(v => v.Contains("no.such_code: no problem text", StringComparison.Ordinal)));
    }

    private static (HttpStatusCode, string?, string?) Short(Problem problem) => (problem.Status, problem.Code, problem.Detail);
}

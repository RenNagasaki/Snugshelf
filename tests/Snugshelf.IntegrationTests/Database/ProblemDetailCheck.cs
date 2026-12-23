using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Snugshelf.Core.Data;
using Snugshelf.Core.Problems;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>
/// The test host's check of every server-localized problem <c>detail</c> (D173): installed by <see cref="TestHost"/> around
/// the host's problem customization, it records a core code without any problem text (its <c>detail</c> is the generic
/// status text) and a <c>detail</c> that carries a GUID, an absolute path outside an admin route or an exception type name, and fails the host's stop with every recorded violation. It checks only a <c>detail</c> the
/// customization set (a site key, a default text or <c>problems.http</c>): the <c>detail</c> of an addon code (D168), which
/// the customization keeps, is exempt.
/// </summary>
public sealed partial class ProblemDetailCheck : IHostedLifecycleService
{
    private readonly ConcurrentQueue<string> _violations = new();

    public static void Install(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var check = new ProblemDetailCheck();
        services.AddSingleton(check);
        services.AddSingleton<IHostedService>(check);
        services.AddOptions<ProblemDetailsOptions>().PostConfigure(options =>
        {
            var inner = options.CustomizeProblemDetails;
            options.CustomizeProblemDetails = context =>
            {
                var before = context.ProblemDetails.Detail;
                inner?.Invoke(context);
                check.Inspect(context, before);
            };
        });
    }

    /// <summary>The violations recorded so far, removed from the check.</summary>
    public IReadOnlyList<string> TakeViolations()
    {
        var taken = new List<string>();
        while (_violations.TryDequeue(out var violation))
            taken.Add(violation);
        return taken;
    }

    /// <summary>Why <paramref name="detail"/> must not reach a client, <c>null</c> when it may.</summary>
    public static string? Violation(string detail, bool adminRoute)
    {
        ArgumentNullException.ThrowIfNull(detail);
        if (GuidText().IsMatch(TestDataRoot().Replace(detail, "snugshelf-it")))
            return "a GUID";
        if (!adminRoute && AbsolutePath().IsMatch(detail))
            return "an absolute path outside an admin route";
        if (ExceptionName().IsMatch(detail))
            return "an exception type name";
        return null;
    }

    private void Inspect(ProblemDetailsContext context, string? before)
    {
        var problem = context.ProblemDetails;
        if (problem.Detail is not { } detail || detail == before)
            return;
        var code = problem.Extensions.TryGetValue(ProblemCodes.Extension, out var value) ? value as string : null;
        var http = context.HttpContext;
        if (code is not null && http.RequestServices.GetService<AddonRegistry>() is { } addons
            && addons.Addons.Any(a => code.StartsWith(a.Id + ".", StringComparison.Ordinal)))
            return;
        if (code is not null && !code.StartsWith("http.", StringComparison.Ordinal) && problem.Status is { } status
            && http.RequestServices.GetService<ILocalizedProblems>() is { } texts
            && (detail == texts.Generic(status, "de") || detail == texts.Generic(status, "en")))
            _violations.Enqueue($"{http.Request.Method} {http.Request.PathBase}{http.Request.Path} -> {status} {code}: no problem text, detail is the generic status text");
        else if (Violation(detail, IsAdminRoute(http)) is { } reason)
            _violations.Enqueue($"{http.Request.Method} {http.Request.PathBase}{http.Request.Path} -> {problem.Status} {code}: {reason} in detail \"{detail}\"");
    }

    private static bool IsAdminRoute(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy == SnugshelfAuth.AdminPolicy) == true;

    public Task StoppedAsync(CancellationToken cancellationToken)
    {
        var violations = TakeViolations();
        return violations.Count == 0
            ? Task.CompletedTask
            : throw new InvalidOperationException("Server-localized problem details that must not reach a client (D173):"
                + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // Every test host keeps its files below snugshelf-it/<32 hex>; that segment is not an id of the server.
    [GeneratedRegex(@"snugshelf-it[/\\](templates-)?[0-9a-fA-F]{32}(?![0-9a-fA-F])", RegexOptions.CultureInvariant)]
    private static partial Regex TestDataRoot();

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|(?<![0-9a-fA-F])[0-9a-fA-F]{32}(?![0-9a-fA-F])", RegexOptions.CultureInvariant)]
    private static partial Regex GuidText();

    [GeneratedRegex(@"(?<![\w.:/\\-])/[\w.~-]+|(?<!\w)[A-Za-z]:\\|\\\\[\w.-]+\\", RegexOptions.CultureInvariant)]
    private static partial Regex AbsolutePath();

    [GeneratedRegex(@"\b\w*Exception\b", RegexOptions.CultureInvariant)]
    private static partial Regex ExceptionName();
}

/// <summary>The check itself: what it refuses, and on the real host which <c>detail</c> it records and that the stop fails.</summary>
public sealed class ProblemDetailCheckTests(PostgresFixture postgres)
{
    private const string Guid = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("The item " + Guid + " is gone.", false, "a GUID")]
    [InlineData("Hash 3f2504e04f8911d39a0c0305e82c3301.", true, "a GUID")]
    [InlineData("The folder “/srv/media” is missing.", false, "an absolute path outside an admin route")]
    [InlineData("The folder “/srv/media” is missing.", true, null)]
    [InlineData("The folder C:\\Media is missing.", false, "an absolute path outside an admin route")]
    [InlineData("The share \\\\nas\\media is missing.", false, "an absolute path outside an admin route")]
    [InlineData("Reading failed with IOException.", true, "an exception type name")]
    [InlineData("The folder “/tmp/snugshelf-it/3f2504e04f8911d39a0c0305e82c3301/media” is missing.", true, null)]
    [InlineData("The folder “/tmp/snugshelf-it/3f2504e04f8911d39a0c0305e82c3301/" + Guid + "” is missing.", true, "a GUID")]
    [InlineData("Try again in 5 seconds. TV/Radio and de-DE, see https://example.org/help, 1 / 2.", false, null)]
    public void A_detail_is_refused_for_a_guid_a_path_outside_admin_routes_and_an_exception_name(string detail, bool adminRoute, string? expected) =>
        Assert.Equal(expected, ProblemDetailCheck.Violation(detail, adminRoute));

    [Fact]
    public async Task The_host_records_a_localized_detail_only_and_fails_its_stop_on_a_violation()
    {
        using var db = await TestDatabase.CreateAsync(DatabaseKind.Sqlite, postgres, Ct);
        var host = await db.StartHostAsync(s => s.AddSingleton<IStartupFilter>(new ProbeFilter()), Ct);
        try
        {
            Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
            using var client = host.CreateClient();
            var check = host.Services.GetRequiredService<ProblemDetailCheck>();

            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(new Uri("/probe/replaced", UriKind.Relative), Ct)).StatusCode);
            Assert.Empty(check.TakeViolations());

            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(new Uri("/probe/localized", UriKind.Relative), Ct)).StatusCode);
            Assert.Equal(
                [$"GET /probe/localized -> 400 request.invalid: a GUID in detail \"“{Guid}” is not a language tag. Enter a tag like de-DE.\""],
                check.TakeViolations());

            await client.GetAsync(new Uri("/probe/localized", UriKind.Relative), Ct);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.DisposeAsync().AsTask());
            Assert.Contains($"GET /probe/localized -> 400 request.invalid: a GUID in detail \"“{Guid}”", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    private sealed class ProbeFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Map("/probe/replaced", branch => branch.Run(context => TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest, title: "Probe.", detail: "Replaced " + Guid + ".",
                extensions: new Dictionary<string, object?> { [ProblemCodes.Extension] = ProblemCodes.BadRequest }).ExecuteAsync(context)));
            app.Map("/probe/localized", branch => branch.Run(context => ApiProblem.Create(
                StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "Probe.",
                text: ProblemText.Of("problems.item.setting_invalid.language_tag", ("value", Guid))).ExecuteAsync(context)));
            next(app);
        };
    }
}

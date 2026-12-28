using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Data;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Http;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons.Transactions;

/// <summary>
/// The client address of addon audit entries (work package m8-addon-host-services scope 5): written in a request, alone
/// and in a transaction, it is the request's; written in a job there is none. Both providers.
/// </summary>
public sealed class AuditAddressTests(PostgresFixture postgres)
{
    private const string Id = "org.example.audited";

    private static readonly IPAddress Client = IPAddress.Parse("203.0.113.7");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task InstallAsync(TestDatabase db)
    {
        var folder = AddonFixtures.Folder(db, new AddonFixture(AppContext.BaseDirectory, Id, "1.0.0"));
        Directory.CreateDirectory(folder);
        File.Copy(typeof(AuditAddressTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = Id,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.8 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(AuditedCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Audited case" },
            ["contributes"] = new JsonObject
            {
                ["endpoints"] = new JsonArray("POST request", "POST job"),
                ["jobs"] = new JsonArray(AuditedCaseAddon.Job),
                ["auditKinds"] = new JsonArray(AuditedCaseAddon.Audit),
            },
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, Id, "1.0.0");
    }

    private static async Task PostAsync(ItemHost host, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/addons/{Id}/{path}");
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        ClientAddressFilter.SetOn(request, Client);
        using var response = await host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_entry_has_the_address_of_its_request_and_none_in_a_job(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db);
        await using var host = await AddonFixtures.StartAsync(db, ClientAddressFilter.AddHeaderOnlyTo);

        await PostAsync(host, "request");
        await PostAsync(host, "job");
        await using var context = await host.ContextAsync();
        await host.WaitForJobAsync(await context.Jobs.Where(j => j.Kind == Id + ":" + AuditedCaseAddon.Job).Select(j => j.Id).SingleAsync(Ct));

        var auditKind = SecurityAuditKind.From(Id + ":" + AuditedCaseAddon.Audit);
        var entries = await context.SecurityAudits.AsNoTracking().Where(a => a.Kind == auditKind).ToListAsync(Ct);
        Assert.Equal(
            [("job alone", null), ("job bound", null), ("request alone", "203.0.113.7"), ("request bound", "203.0.113.7")],
            entries.Select(e => (JsonNode.Parse(e.Detail)!["via"]!.GetValue<string>(), e.Ip)).OrderBy(e => e.Item1, StringComparer.Ordinal));
    }
}

/// <summary>Throwaway addon of <see cref="AuditAddressTests"/>: an endpoint and a job, each writing one entry alone and one in a transaction.</summary>
public sealed class AuditedCaseAddon : IAddon
{
    public const string Audit = "audited";
    public const string Job = "audit-job";

    public void Configure(IAddonBuilder builder)
    {
        builder.AddAuditKind(Audit);
        builder.AddJob<AuditedJob>(Job);
        builder.MapPost("request", AddonEndpointPolicy.Admin, AddonRateLimit.Api, async request =>
        {
            await WriteAsync("request", request.Services.GetRequiredService<IAddonAudit>(), request.Services.GetRequiredService<IAddonTransactions>(),
                request.RequestAborted);
            return AddonResult.NoContent();
        });
        builder.MapPost("job", AddonEndpointPolicy.Admin, AddonRateLimit.Api, async request =>
        {
            await request.Services.GetRequiredService<IAddonJobScheduler>().EnqueueAsync(Job, cancellationToken: request.RequestAborted);
            return AddonResult.NoContent();
        });
    }

    public static async Task WriteAsync(string from, IAddonAudit audit, IAddonTransactions transactions, CancellationToken cancellationToken)
    {
        await audit.WriteAsync(Audit, new JsonObject { ["via"] = from + " alone" }, cancellationToken: cancellationToken);
        await transactions.RunAsync(async (bound, ct) =>
        {
            await bound.Audit.WriteAsync(Audit, new JsonObject { ["via"] = from + " bound" }, cancellationToken: ct);
            return true;
        }, cancellationToken);
    }
}

public sealed class AuditedJob(IAddonAudit audit, IAddonTransactions transactions) : IAddonJobHandler
{
    public Task RunAsync(IAddonJobContext context, CancellationToken cancellationToken) =>
        AuditedCaseAddon.WriteAsync("job", audit, transactions, cancellationToken);
}

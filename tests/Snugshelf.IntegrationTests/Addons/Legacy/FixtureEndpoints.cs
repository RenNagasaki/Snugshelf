using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Legacy;
using Snugshelf.Server.Tests.Addons.Packages;
using Snugshelf.Server.Views.Enrichment;

namespace Snugshelf.IntegrationTests.Addons.Legacy;

/// <summary>
/// The operations below <c>/api/v1/fixture</c> the test host declares for <c>snugshelf.fixture</c>; its handlers are in
/// <c>FixtureOperations</c> of the fixture project. The anonymous callback redirects while the addon is absent.
/// </summary>
internal sealed class FixtureEndpoints : ILegacyEndpoints
{
    public const string AbsentTarget = "/account/fixture?linkError=absent";

    public static readonly string[] Ids = ["getFixtureShelf", "setFixtureShelf", "clearFixtureShelf", "getFixtureProblem", "fixtureCallback"];

    /// <summary>The fixture's <c>FixtureOperations.Marker</c>: the operations it registers, one per line.</summary>
    private const string Marker = "legacy-operations";

    public string AddonId => FirstPartyHost.Id;

    public IReadOnlyList<LegacyOperation> Operations { get; } =
    [
        .. Ids[..^1].Select(id => new LegacyOperation(id)),
        new LegacyOperation("fixtureCallback", _ => AddonResult.Redirect(AbsentTarget)),
    ];

    /// <summary>A bundle whose fixture answers <paramref name="operations"/>.</summary>
    public static string Bundle(FirstPartyHost first, params string[] operations)
    {
        var folder = first.Source();
        File.WriteAllLines(Path.Combine(folder, Marker), operations);
        return first.Bundle(TestPackages.Build(folder, new TestPackageOptions { SigningKey = FirstPartyHost.BundleKey }));
    }

    /// <summary>A started host that declares the operations and has the fixture answering all of them.</summary>
    public static async Task<ItemHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, params (string Key, string? Value)[] settings)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        return await first.StartAsync(Bundle(first, Ids), Declare, settings);
    }

    public static void Declare(IServiceCollection services) => services.AddSingleton<ILegacyEndpoints, FixtureEndpoints>();

    public void Map(RouteGroupBuilder api)
    {
        var fixture = api.MapGroup("/fixture").RequireAuthorization();
        fixture.MapGet("/shelf/{shelfId:guid}", GetShelfAsync).WithName("getFixtureShelf").WithEnrichedModel(EnrichedModels.PlaylistSummary);
        fixture.MapPut("/shelf/{shelfId:guid}", SetShelfAsync).WithName("setFixtureShelf");
        fixture.MapDelete("/shelf/{shelfId:guid}", ClearShelfAsync).WithName("clearFixtureShelf");
        fixture.MapGet("/problem", GetProblemAsync).WithName("getFixtureProblem");
        fixture.MapGet("/callback", CallbackAsync).AllowAnonymous().WithName("fixtureCallback");
    }

    private static Task<IResult> GetShelfAsync(Guid shelfId, HttpContext context, ILegacyDispatcher addon) => addon.DispatchAsync(context, "getFixtureShelf");

    private static Task<IResult> SetShelfAsync(Guid shelfId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ShelfBody? input,
        HttpContext context, ILegacyDispatcher addon) => addon.DispatchAsync(context, "setFixtureShelf", input);

    private static Task<IResult> ClearShelfAsync(Guid shelfId, HttpContext context, ILegacyDispatcher addon) => addon.DispatchAsync(context, "clearFixtureShelf");

    private static Task<IResult> GetProblemAsync(HttpContext context, ILegacyDispatcher addon) => addon.DispatchAsync(context, "getFixtureProblem");

    private static Task<IResult> CallbackAsync(HttpContext context, ILegacyDispatcher addon) => addon.DispatchAsync(context, "fixtureCallback");

    internal sealed record ShelfBody(string? Name, int? Books);
}

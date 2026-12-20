using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Catalogue;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Tests.Views.Enrichment;

/// <summary>
/// The enrichment as the host registers it (<see cref="ModelEnrichmentServices"/>), with the clock fixed at
/// <see cref="Now"/> and the server time zone Europe/Berlin.
/// </summary>
internal static class EnrichmentRig
{
    public static readonly DateTimeOffset Now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
    public static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static readonly Lazy<ServiceProvider> Services = new(() =>
    {
        var services = new ServiceCollection();
        var texts = new ServerTexts(ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly), fallBackToEnglish: false);
        services.AddSingleton<IServerTexts>(texts);
        services.AddSingleton<INotificationTexts>(new NotificationTexts(texts, new AddonRegistry()));
        services.AddSingleton<ILabelFormatter>(new LabelFormatter(texts, new FakeTimeProvider(Now), Berlin));
        services.AddSingleton(SettingsLoadResult.Valid(new SnugshelfSettings(), Berlin));
        services.AddSingleton<IItemKinds>(new ItemKindRegistry([.. ((ILibraryType[])[new MoviesType(), new ShowsType(), new ClipsType()]).Select(ContractLibraryTypes.BuiltIn)]));
        services.AddSnugshelfModelEnrichment("v1");
        services.AddSingleton<IEnrichmentRequests>(new FixedRequests(EnrichmentRequest.None));
        return services.BuildServiceProvider();
    });

    public static IModelEnrichment Pipeline => Services.Value.GetRequiredService<IModelEnrichment>();

    public static IDocumentDataTransform Transform => Services.Value.GetRequiredService<IDocumentDataTransform>();

    public static IEnumerable<IModelEnricher> Enrichers => Services.Value.GetServices<IModelEnricher>();

    /// <summary>A catalogue with the given policy and admin capability, for a user with or without the admin role.</summary>
    public static ResolveContext Context(string? storePolicy = null, bool adminCapability = false, bool userIsAdmin = false, string language = "de") =>
        new(new ClientCatalogueDocument(
                new ClientCatalogueClient("test", "1.0.0", "tvos"), [1], [], [], [],
                new ClientCatalogueCapabilities(["focus"], false, adminCapability, storePolicy, ["de", "en"])),
            new string('a', 64), userIsAdmin, language);

    public static ResolveContext Apple(string language = "de") => Context(ClientCatalogueValues.StorePolicyApple, language: language);

    public static JsonObject Enrich(string model, JsonObject entry, ResolveContext context, EnrichmentRequest? request = null)
    {
        Pipeline.Apply(entry, model, context, request);
        return entry;
    }

    /// <summary>The document transform with <paramref name="request"/> as the request of every section source.</summary>
    public static IDocumentDataTransform TransformWith(EnrichmentRequest request) => new DocumentDataTransform(Pipeline, new FixedRequests(request));

    /// <summary>A request of <paramref name="caller"/> for <paramref name="operation"/> with route or query values.</summary>
    public static EnrichmentRequest Request(Guid? caller, string? operation = null, params (string Name, string Value)[] values) =>
        EnrichmentRequest.For(caller, operation, values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal));

    private sealed class FixedRequests(EnrichmentRequest request) : IEnrichmentRequests
    {
        public Task<EnrichmentRequest> ForHttpAsync(HttpContext http, string operation, CancellationToken cancellationToken) => Task.FromResult(request);

        public EnrichmentRequest ForSource(DataSource? source, bool callerIsAdmin) => request;
    }

    public static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    public static string? Label(JsonObject entry, string key) => entry["labels"]?[key]?.GetValue<string>();
}

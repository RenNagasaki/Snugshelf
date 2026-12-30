using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Managers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Integrations.Registries;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>The *arr request backend and media manager of a host as the core calls them, with the stored service rows.</summary>
internal static class ArrContract
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static IRequestBackend ArrBackend(this IServiceProvider services, ArrApp app) =>
        services.GetRequiredService<IRequestBackends>().For(ArrSeam.AddonId, app.KindKey())!;

    public static IMediaManager ArrManager(this IServiceProvider services, ArrApp app) =>
        services.GetRequiredService<IMediaManagers>().For(ArrSeam.AddonId, app.KindKey())!;

    public static async Task<ServiceRecord> ArrServiceAsync(this IServiceProvider services, Guid id)
    {
        await using var db = await services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);
        return ServiceRecords.Of(await db.ExternalServices.AsNoTracking().SingleAsync(s => s.Id == id, Ct));
    }

    /// <summary>Every service of the kind in id order.</summary>
    public static async Task<IReadOnlyList<ServiceRecord>> ArrServicesAsync(this IServiceProvider services, ArrApp app)
    {
        var kind = app.KindKey();
        await using var db = await services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);
        var rows = await db.ExternalServices.AsNoTracking().Where(s => s.AddonId == ArrSeam.AddonId && s.Kind == kind).ToListAsync(Ct);
        return [.. rows.OrderBy(s => s.Id).Select(ServiceRecords.Of)];
    }

    public static async Task<IOwnershipSnapshot> ArrSnapshotAsync(this IServiceProvider services, ArrApp app) =>
        await services.ArrManager(app).LoadSnapshotAsync(await services.ArrServicesAsync(app), app.ContentKind(), Ct);

    /// <summary>The added dates of the files under <paramref name="folders"/>, as a scan asks for them.</summary>
    public static async Task<IReadOnlyDictionary<string, DateTimeOffset>> ArrDatesAsync(this IServiceProvider services, ArrApp app, params string[] folders)
    {
        var dates = await services.ArrManager(app).GetDateAddedAsync(await services.ArrServicesAsync(app), app.ContentKind(), folders, Ct);
        Assert.NotNull(dates);
        return dates;
    }

    /// <summary>The context the request service builds for <paramref name="request"/> on <paramref name="target"/>.</summary>
    public static async Task<RequestSendContext> ArrSendContextAsync(
        this IServiceProvider services, MediaRequest request, ExternalServiceTarget target, string userName, bool anime) => new()
    {
        RequestId = request.Id,
        ContentKind = RequestTargetKeys.ContentKindOf(request.Kind),
        CatalogueProviderId = request.CatalogueProvider,
        CatalogueKey = request.CatalogueKey,
        AlternateIds = request.AlternateIds ?? new Dictionary<string, string>(),
        Seasons = request.Seasons?.Select(n => new RequestSendSeason(n, request.AiredEpisodes?.GetValueOrDefault(n) ?? [])).ToList(),
        Quality = RequestTargetKeys.QualityOf(request.Is4K),
        Service = await services.ArrServiceAsync(target.ServiceId),
        TargetSettingsJson = target.Settings,
        OverridesJson = request.TargetSettings,
        IsAnime = anime,
        UserId = request.UserId,
        UserName = userName,
    };
}

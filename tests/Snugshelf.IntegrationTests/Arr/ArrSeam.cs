using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Security;
using Snugshelf.Data;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>A webhook secret audit entry: the service it names and whether the secret was renewed.</summary>
internal sealed record ArrSecretAudit(Guid? ActorId, string? Ip, Guid ServiceId, bool Renewed, string Detail);

/// <summary>Every value of the *arr tests that changes when *arr moves into the addon <c>snugshelf.arr</c>.</summary>
internal static class ArrSeam
{
    public const string AddonId = "snugshelf.arr";

    public const string HttpClientName = "addon:snugshelf.arr:arr";

    /// <summary>Stored <c>MediaRequest.FailureCode</c> of a send that failed.</summary>
    public const string SendUnreachable = "snugshelf.arr.unreachable";

    public const string SendRefused = "snugshelf.arr.refused";

    public const string SendSeasonUnknown = "snugshelf.arr.season_unknown";

    public const string SendInstanceGone = "snugshelf.arr.instance_gone";

    /// <summary>Problem code of a create or approve whose overrides the backend refuses.</summary>
    public const string OverridesInvalid = "snugshelf.arr.overrides_invalid";

    public const string SecretAuditKind = "snugshelf.arr:webhook-secret-issued";

    private const string SecretAuditServiceField = "serviceId";

    /// <summary>Answers every *arr call of the host with <paramref name="handler"/>.</summary>
    public static IServiceCollection UseArr(this IServiceCollection services, HttpMessageHandler handler)
    {
        services.AddHttpClient(HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        return services;
    }

    public static async Task<List<ArrSecretAudit>> SecretAuditsAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.SecurityAudits.AsNoTracking().OrderBy(a => a.Id).ToListAsync(cancellationToken);
        return
        [
            .. rows.Where(a => a.Kind.ToString() == SecretAuditKind).Select(a =>
            {
                using var detail = JsonDocument.Parse(a.Detail!);
                return new ArrSecretAudit(a.ActorId, a.Ip, detail.RootElement.GetProperty(SecretAuditServiceField).GetGuid(),
                    detail.RootElement.GetProperty("renewed").GetBoolean(), a.Detail!);
            }),
        ];
    }
}

using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Integrations;

namespace Snugshelf.Integrations.Registries;

/// <summary>The contract view of a service row, the one mapping every caller of a backend or manager uses.</summary>
public static class ServiceRecords
{
    public static ServiceRecord Of(ExternalService row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.Kind, row.Name, row.BaseUrl, row.Settings, ExternalServiceChange.PointsOf(row.Points),
            !string.IsNullOrEmpty(row.SecretEncrypted), !string.IsNullOrEmpty(row.WebhookSecretHash), row.Version) { CreatedAt = row.CreatedAt };
    }

    public static ServiceTargetRecord Of(ExternalServiceTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new(target.Id, target.ServiceId, target.ContentKind, target.Name, target.Quality, target.IsDefault, target.Settings, target.Version)
        {
            CreatedAt = target.CreatedAt,
        };
    }
}

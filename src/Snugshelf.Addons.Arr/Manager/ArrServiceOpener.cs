using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// A service ready for calls. <see cref="Code"/> tells why it is not: <see cref="ArrErrors.ApiKeyUnreadable"/>,
/// <see cref="ArrErrors.NotFound"/> (deleted meanwhile) or <see cref="ArrErrors.Unreachable"/> (the time was over).
/// </summary>
internal sealed record ArrOpenedService(ArrInstanceConnection Instance, string? Code)
{
    public Guid Id => Instance.Id;
}

/// <summary>Service records as connections with the stored key; a service that cannot be asked is a result, never an exception.</summary>
internal sealed class ArrServiceOpener(IAddonServices services)
{
    /// <summary>Without <paramref name="scope"/> (the operations) only <paramref name="cancellationToken"/> ends the read.</summary>
    public async Task<ArrOpenedService> OpenAsync(ServiceRecord service, ArrBudgetScope? scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        try
        {
            var instance = scope is null
                ? await ArrConnections.ConnectAsync(service, services.ReadSecretAsync, cancellationToken).ConfigureAwait(false)
                : await scope.RunAsync(token => ArrConnections.ConnectAsync(service, services.ReadSecretAsync, token)).ConfigureAwait(false);
            return new ArrOpenedService(instance, instance.Connection is null ? ArrErrors.ApiKeyUnreadable : null);
        }
        catch (AddonServiceException e) when (e.Code == AddonServiceCodes.NotFound)
        {
            return new ArrOpenedService(ArrConnections.Connect(service, null), ArrErrors.NotFound);
        }
        catch (ArrApiException e)
        {
            return new ArrOpenedService(ArrConnections.Connect(service, null), e.Code);
        }
    }
}

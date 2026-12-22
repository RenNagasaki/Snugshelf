namespace Snugshelf.Data.Integrations;

/// <summary>The Data Protection purpose of <c>ExternalService.SecretEncrypted</c>, shared by the *arr code and the addon services.</summary>
public static class ServiceSecretProtection
{
    /// <summary>Changing it makes every stored service secret unreadable; the value predates the neutral tables.</summary>
    public const string Purpose = "Snugshelf.Integrations.ArrInstance.ApiKey";
}

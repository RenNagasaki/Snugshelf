namespace Snugshelf.Core.Cleanup;

/// <summary>Refusal codes a cleanup participant returns for a service change (<c>IExternalServiceChangeParticipant</c>).</summary>
public static class ServiceChangeCodes
{
    /// <summary>
    /// The service cannot be deleted while an <c>Executing</c> candidate has a file deleted through it. The stored value
    /// stays the *arr code until the first-party plan renames it.
    /// </summary>
    public const string InstanceBusy = "arr.instance_busy";
}

namespace Snugshelf.Core.Integrations;

/// <summary>Codes about *arr instances that modules outside <c>Integrations</c> return (Cleanup may not reference it).</summary>
public static class ArrInstanceCodes
{
    /// <summary>Delete refused while an <c>Executing</c> deletion candidate has files deleted through the instance (D145), 409.</summary>
    public const string InstanceBusy = "arr.instance_busy";
}

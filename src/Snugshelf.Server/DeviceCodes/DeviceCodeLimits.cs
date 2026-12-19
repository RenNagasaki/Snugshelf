namespace Snugshelf.Server.DeviceCodes;

/// <summary>
/// Caps on open device codes, registered as a singleton by <see cref="DeviceCodesModule.AddSnugshelfDeviceCodes"/> with
/// the values of <see cref="DeviceCodeRules"/>. Not a setting: only the test host registers other values.
/// </summary>
public sealed class DeviceCodeLimits
{
    public int MaxOpenPerPartition { get; init; } = DeviceCodeRules.MaxOpenPerPartition;

    public int MaxOpenTotal { get; init; } = DeviceCodeRules.MaxOpenTotal;
}

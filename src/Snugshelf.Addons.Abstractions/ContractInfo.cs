namespace Snugshelf.Addons.Abstractions;

/// <summary>Identity of the addon contract (ADDONS.md 2.1). An addon's manifest names the range it was built against.</summary>
public static class ContractInfo
{
    public const string Name = "Snugshelf.Addons.Abstractions";

    /// <summary>The contract version this assembly provides; minor versions only add, a major version is a break.</summary>
    public const string Version = "1.10.0";
}

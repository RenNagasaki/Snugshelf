namespace Snugshelf.Addons.Abstractions.Jobs;

/// <summary>
/// Ends an addon job as failed with <see cref="Code"/> (local, the host stores <c>&lt;addonId&gt;.&lt;code&gt;</c>).
/// </summary>
public sealed class AddonJobFailedException : Exception
{
    public AddonJobFailedException()
        : this("failed")
    {
    }

    public AddonJobFailedException(string code)
        : this(code, null)
    {
    }

    public AddonJobFailedException(string code, Exception? innerException)
        : base($"Addon job failed with code '{code}'.", innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Code = code;
    }

    public string Code { get; }
}

namespace Snugshelf.Core.Themes;

/// <summary>A theme source failed or ran out of time (D162); the refresh keeps that source's rows of the item.</summary>
public sealed class ThemeSourceFailedException(string sourceName) : Exception($"Theme source {sourceName} failed.")
{
    public string SourceName { get; } = sourceName;
}

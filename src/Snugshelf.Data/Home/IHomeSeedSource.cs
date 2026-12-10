namespace Snugshelf.Data.Home;

/// <summary>The seed of a <c>GET /home</c> call without <c>?seed</c> (D152); replaceable so tests decide it.</summary>
public interface IHomeSeedSource
{
    int Next();
}

public sealed class RandomHomeSeedSource : IHomeSeedSource
{
    public int Next() => Random.Shared.Next(int.MinValue, int.MaxValue);
}

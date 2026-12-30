namespace Snugshelf.Addons.Arr;

/// <summary>The failure codes of a send; the host stores them with the prefix <c>snugshelf.arr.</c>.</summary>
internal static class ArrSendFailures
{
    /// <summary>No usable answer: down, too slow, a rejected or unreadable API key, a 5xx or a broken body.</summary>
    public const string Unreachable = "unreachable";

    /// <summary>The instance answered 4xx, or the request lacks what the instance needs.</summary>
    public const string Refused = "refused";

    public const string SeasonUnknown = "season_unknown";

    /// <summary>The service of the request target no longer exists.</summary>
    public const string InstanceGone = "instance_gone";
}

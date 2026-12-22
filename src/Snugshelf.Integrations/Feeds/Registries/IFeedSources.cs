using Snugshelf.Addons.Abstractions.Feeds;

namespace Snugshelf.Integrations.Feeds.Registries;

/// <summary>
/// The feed sources of this start as contract instances (decisions 12 and 13, implemented by the host). Every instance comes
/// guarded: a fresh scope and a time limit per call (resolve 10 s, fetch 30 s, play target 5 s) and the value checks of
/// <see cref="FeedRules"/> plus the play engine among the addon's <c>contributes.engines</c>. A throw, the time limit or a
/// refused value raises <c>addon.handler_failed</c> once per addon and hour and throws <see cref="FeedSourceFailedException"/>.
/// An <see cref="FeedResolution.Invalid"/> code within the rule comes back as <c>&lt;addonId&gt;.&lt;code&gt;</c>.
/// Registration order and availability: <c>IFeedSourceRegistry</c>.
/// </summary>
public interface IFeedSources
{
    /// <summary>The feed source of <paramref name="addonId"/>; <c>null</c> when the addon registers none. Throws before the freeze.</summary>
    IFeedSource? For(string addonId);
}

/// <summary>
/// A guarded feed source call failed (decision 13): it threw, ran past its time limit or returned a value outside the rules.
/// The host has reported it; a resolve or play target answers 502 <c>feed.source_failed</c>, a fetch counts a failed run.
/// </summary>
public sealed class FeedSourceFailedException(string addonId, string message) : Exception(message)
{
    public string AddonId { get; } = addonId;
}

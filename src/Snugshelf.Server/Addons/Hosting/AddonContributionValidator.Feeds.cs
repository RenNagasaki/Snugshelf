using Snugshelf.Addons.Abstractions.Feeds;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>The feed source of an addon as read at load (contract 1.6.0): the library types it serves, fixed for the start.</summary>
public sealed record AddonFeedSource(string Name, Type SourceType, IReadOnlyList<string> LibraryTypes);

public static partial class AddonContributionValidator
{
    /// <summary>The translation key of a feed source's label.</summary>
    public static string FeedSourceLabelKey(string name) => "feedSources." + name;

    private static AddonFeedSource? CheckFeeds(AddonContributions contributions, IServiceProvider services, AddonTexts texts,
        AddonTakenNames taken, IReadOnlyList<AddonLibraryType> ownTypes)
    {
        var registrations = contributions.FeedSources;
        if (registrations.Count > 1)
            Fail($"feed source '{registrations[1].Name}': the addon registers a second feed source; at most one is allowed.");
        if (registrations.Count == 0)
            return null;

        var registration = registrations[0];
        var name = registration.Name;
        var what = $"feed source '{name}'";
        if (!FeedRules.IsValidSourceName(name))
            Fail($"{what}: the name does not match {FeedRules.SourceNamePattern}.");

        List<string> libraryTypes = ReadProvider("feed source", name, registration.SourceType, services, (IFeedSource source) =>
            (List<string>)[.. (source.LibraryTypes ?? throw new InvalidOperationException("its library types are null."))
                .Select(t => t ?? throw new InvalidOperationException("it lists a null library type."))]);
        if (libraryTypes.Count == 0)
            Fail($"{what} serves no library type.");
        Unique($"library type of {what}", libraryTypes);

        // A type without items has no kinds (the loader refuses a type whose kinds and HasItems disagree).
        var known = new Dictionary<string, (bool HasItems, bool HasOwnView, string Owner)>(StringComparer.Ordinal);
        foreach (var shape in taken.BuiltIns.LibraryTypeShapes)
            known.TryAdd(shape.Name, (shape.HasItems, shape.HasOwnLibraryView, "built-in"));
        foreach (var addon in taken.Earlier)
        {
            foreach (var type in addon.Named.LibraryTypes)
                known.TryAdd(type.Name, (type.Kinds.Count > 0, addon.Contributions.LibraryViews.Any(v => v.LibraryType == type.Name), "addon " + addon.Id));
        }
        foreach (var type in ownTypes)
            known.TryAdd(type.Name, (type.Kinds.Count > 0, contributions.LibraryViews.Any(v => v.LibraryType == type.Name), "this addon"));

        foreach (var type in libraryTypes)
        {
            if (!known.TryGetValue(type, out var found))
                Fail($"{what} serves the library type '{type}', which is neither a built-in type, a type of an addon earlier in load order nor a type of this addon.");
            if (found.HasItems)
                Fail($"{what} serves the library type '{type}' ({found.Owner}), which holds items.");
            if (found.HasOwnView)
                Fail($"{what} serves the library type '{type}' ({found.Owner}), which has an own library view.");
        }
        RequireEnglish(texts, FeedSourceLabelKey(name), what);
        return new AddonFeedSource(name, registration.SourceType, libraryTypes);
    }
}

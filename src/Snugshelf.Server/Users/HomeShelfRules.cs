using System.Text.Json;
using System.Text.RegularExpressions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Users;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Users;

/// <summary>One entry of <c>PUT /users/me/home-shelves</c>; both fields are required.</summary>
public sealed record HomeShelfInput(string? Key = null, bool? On = null);

/// <summary>
/// The home shelves of a user as <c>GET /users/me/home-shelves</c> returns them: <see cref="Stored"/> tells whether the
/// user stored a list, <see cref="Shelves"/> is that list (unknown keys included) with the missing known keys appended
/// in default order and switched on.
/// </summary>
public sealed record HomeShelvesView(bool Stored, IReadOnlyList<HomeShelf> Shelves);

/// <summary>
/// Home shelves (VIEWS.md 8.2 <c>settings/sections</c>), stored in <see cref="User.Sections"/> as a JSON array of
/// <c>{ "key", "on" }</c> in the user's order. Like the sidebar order (D150) the keys are open: a client may store keys
/// this server does not know, they are kept and returned.
/// </summary>
public static partial class HomeShelfRules
{
    public const int MaxShelves = 64;

    public const int MaxKeyLength = 100;

    /// <summary>The shelves the server knows, in default order.</summary>
    public static readonly IReadOnlyList<string> KnownKeys =
        ["featured", "continue-watching", "recommendations", "recently-added", "surprise", "next-up", "watchlist", "soon-deleted"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"^[a-z0-9:-]{1,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    /// <summary>The refusal of an invalid list (field <c>shelves</c>), <c>null</c> when valid.</summary>
    public static SettingsError? Validate(IReadOnlyList<HomeShelfInput?>? shelves)
    {
        if (shelves is null)
            return Refused("shelves is required.", ProblemText.Of("problems.request.invalid.users_shelves_required"));
        if (shelves.Count > MaxShelves)
            return Refused($"shelves holds at most {MaxShelves} entries.", ProblemText.Of("problems.request.invalid.users_shelves_count", ("max", MaxShelves)));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var shelf in shelves)
        {
            if (shelf?.Key is not { } key || !KeyPattern().IsMatch(key))
                return Refused($"Every key has 1 to {MaxKeyLength} characters of a-z, 0-9, ':' and '-'.", ProblemText.Of("problems.request.invalid.users_shelves_key"));
            if (shelf.On is null)
                return Refused($"The entry '{key}' needs on.", ProblemText.Of("problems.request.invalid.users_shelves_on_missing"));
            if (!seen.Add(key))
                return Refused($"The key '{key}' occurs twice.", ProblemText.Of("problems.request.invalid.users_shelves_twice"));
        }
        return null;
    }

    private static SettingsError Refused(string message, ProblemText text) =>
        new(ProblemCodes.BadRequest, message, text, new ProblemField("shelves", text));

    public static string Serialize(IReadOnlyList<HomeShelf> shelves) => JsonSerializer.Serialize(shelves, Json);

    /// <summary>The stored list, <c>null</c> when nothing is stored or the value is not a valid list.</summary>
    public static IReadOnlyList<HomeShelf>? Read(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return null;
        try
        {
            if (JsonSerializer.Deserialize<HomeShelfInput?[]>(json, Json) is not { } entries || Validate(entries) is not null)
                return null;
            return [.. entries.Select(e => new HomeShelf(e!.Key!, e.On!.Value))];
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The shelves of <paramref name="user"/> as the API returns them; the <c>home</c> view applies them too.</summary>
    public static HomeShelvesView Resolve(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return Resolve(Read(user.Sections));
    }

    /// <summary><paramref name="stored"/> with the missing known keys appended in default order, switched on.</summary>
    public static HomeShelvesView Resolve(IReadOnlyList<HomeShelf>? stored)
    {
        var list = stored ?? [];
        var present = list.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        return new(stored is not null, [.. list, .. KnownKeys.Where(k => !present.Contains(k)).Select(k => new HomeShelf(k, true))]);
    }
}

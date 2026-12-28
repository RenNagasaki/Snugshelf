using System.Globalization;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.Fixtures.FirstParty;

/// <summary>
/// The operations of the server this addon answers (contract 1.8.0). Only hosts that declare them accept a handler, so
/// it registers exactly the ids listed in the file <see cref="Marker"/> of the addon folder, one per line, and none without it.
/// </summary>
internal static class FixtureOperations
{
    public const string Marker = "legacy-operations";

    private static readonly Dictionary<string, Func<AddonLegacyRequest, Task<AddonResult>>> Handlers = new(StringComparer.Ordinal)
    {
        ["getFixtureShelf"] = GetShelfAsync,
        ["setFixtureShelf"] = SetShelfAsync,
        ["clearFixtureShelf"] = _ => Task.FromResult(AddonResult.NoContent()),
        ["getFixtureProblem"] = GetProblemAsync,
        ["fixtureCallback"] = CallbackAsync,
    };

    public static void Register(IAddonBuilder builder)
    {
        var marker = Path.Combine(builder.Context.Folder, Marker);
        if (!File.Exists(marker))
            return;
        var firstParty = (IFirstPartyBuilder)builder;
        foreach (var id in File.ReadAllLines(marker))
            firstParty.HandleLegacy(id, Handlers[id]);
    }

    /// <summary>Answers in the shape of the server's <c>PlaylistSummary</c>: <c>entryCount</c> from the query, the name in the request language.</summary>
    private static Task<AddonResult> GetShelfAsync(AddonLegacyRequest request) => Task.FromResult(AddonResult.Json(new Shelf(
        request.RouteValues["shelfId"], $"{request.Language} {request.UserId} {request.Viewer.IsAdmin}",
        int.Parse(request.GetQuery("entryCount") ?? "0", CultureInfo.InvariantCulture))));

    private static async Task<AddonResult> SetShelfAsync(AddonLegacyRequest request)
    {
        var first = await request.ReadJsonAsync<ShelfInput>().ConfigureAwait(false);
        var second = await request.ReadJsonAsync<ShelfInput>().ConfigureAwait(false);
        return AddonResult.Json(new ShelfAnswer(first is not null, first?.Name, first?.Books, first == second));
    }

    /// <summary>The problem <c>?code=</c> with <c>?variant=</c> and every other query value as an argument (<c>max</c> as a number).</summary>
    public static Task<AddonResult> GetProblemAsync(AddonRequest request)
    {
        var arguments = new Dictionary<string, object?>();
        if (request.GetQuery("max") is { } max)
            arguments["max"] = int.Parse(max, CultureInfo.InvariantCulture);
        if (request.GetQuery("name") is { } name)
            arguments["name"] = name;
        return Task.FromResult(AddonResult.Problem(request.GetQuery("code")!, 409, request.GetQuery("variant"), arguments.Count == 0 ? null : arguments));
    }

    /// <summary>Redirects to <c>?to=</c>; without it answers what an anonymous caller sees of the request.</summary>
    private static Task<AddonResult> CallbackAsync(AddonLegacyRequest request)
    {
        if (request.GetQuery("to") is { } target)
            return Task.FromResult(AddonResult.Redirect(target));
        string? refusal = null;
        try
        {
            _ = request.UserId;
        }
        catch (InvalidOperationException e)
        {
            refusal = e.Message;
        }
        return Task.FromResult(AddonResult.Json(new CallbackAnswer(request.CallerId, refusal, request.BasePath, request.GetAbsoluteUrl("/api/v1/fixture/callback"))));
    }
}

public sealed record Shelf(string Id, string Name, int EntryCount);

public sealed record ShelfInput(string? Name, int? Books);

public sealed record ShelfAnswer(bool HasBody, string? Name, int? Books, bool ReadTwice);

public sealed record CallbackAnswer(Guid? CallerId, string? UserIdRefusal, string BasePath, string AbsoluteUrl);

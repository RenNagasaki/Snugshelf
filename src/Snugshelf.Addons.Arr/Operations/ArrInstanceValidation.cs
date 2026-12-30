using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>The rules of an instance's name, address, path mappings and API key.</summary>
internal static class ArrInstanceValidation
{
    public const int MaxPathMappings = 50;

    public const int MaxNameLength = 200;

    public const int MaxBaseUrlLength = 2000;

    public const int MaxApiKeyLength = 200;

    /// <summary>Upper bound of the path mappings as JSON.</summary>
    public const int MaxPathMappingsLength = 8000;

    /// <summary>
    /// Exactly one of the service to store and the refusal. <paramref name="settings"/> are the stored ones; an omitted
    /// <c>removeEntryAfterDelete</c> keeps its value, an empty API key gives no secret.
    /// </summary>
    public static (ServiceInput? Service, AddonResult? Refused) Check(ArrKind kind, ArrInstanceInput input, ArrServiceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(settings);
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaxNameLength)
            return TooLong(ArrErrors.NameInvalid, "length", MaxNameLength);

        var url = input.BaseUrl?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !string.IsNullOrEmpty(uri.UserInfo) || url.Length > MaxBaseUrlLength)
            return (null, ArrAnswers.Problem(ArrErrors.UrlInvalid, 400));

        var mappings = new List<PathMapping>();
        foreach (var mapping in input.PathMappings ?? [])
        {
            var from = mapping?.From is { } f ? LocalPaths.TrimEnd(f) : string.Empty;
            var to = LocalPaths.NormalizeLocal(mapping?.To);
            if (from.Length == 0 || (!from.StartsWith('/') && !LocalPaths.IsWindows(from)) || to is null)
                return (null, ArrAnswers.Problem(ArrErrors.PathMappingInvalid, 400));
            if (mappings.Any(m => m.From == from))
                return (null, ArrAnswers.Problem(ArrErrors.PathMappingInvalid, 400, "admin_duplicate", "path", from));
            mappings.Add(new PathMapping(from, to));
        }
        if (mappings.Count > MaxPathMappings)
            return TooLong(ArrErrors.PathMappingInvalid, "too_many", MaxPathMappings);
        if (ArrSettingsJson.Write(mappings).Length > MaxPathMappingsLength)
            return (null, ArrAnswers.Problem(ArrErrors.PathMappingInvalid, 400, "too_long"));

        var apiKey = string.IsNullOrWhiteSpace(input.ApiKey) ? null : input.ApiKey.Trim();
        if (apiKey?.Length > MaxApiKeyLength)
            return TooLong(ArrErrors.ApiKeyRequired, "too_long", MaxApiKeyLength);

        var stored = settings with
        {
            PathMappings = mappings,
            RemoveEntryAfterDelete = input.RemoveEntryAfterDelete ?? settings.RemoveEntryAfterDelete,
        };
        return (new ServiceInput(ArrKinds.ToKey(kind), name, uri.GetLeftPart(UriPartial.Path).TrimEnd('/'), stored.Write(), apiKey), null);

        static (ServiceInput?, AddonResult?) TooLong(string code, string variant, int max) => (null, ArrAnswers.Problem(code, 400, variant, "max", max));
    }
}

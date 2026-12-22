using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Integrations.Requests;

/// <summary>A request's title ids (D166, decision 7): the catalogue id of a stored request; the *arr helpers live in the *arr code.</summary>
public static class RequestTitleIds
{
    public static CatalogueId Of(MediaRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CatalogueId.FromStored(request.CatalogueProvider, request.CatalogueKey);
    }
}

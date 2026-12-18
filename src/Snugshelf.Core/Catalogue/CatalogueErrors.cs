namespace Snugshelf.Core.Catalogue;

/// <summary>Problem codes of catalogue title ids, shared by every module that reads one from a client.</summary>
public static class CatalogueErrors
{
    /// <summary>400: a malformed catalogue id or a key the provider can never have.</summary>
    public const string IdInvalid = "discover.id_invalid";

    /// <summary>404: the catalogue does not know the title, or no catalogue serves its provider.</summary>
    public const string NotFound = "discover.not_found";
}

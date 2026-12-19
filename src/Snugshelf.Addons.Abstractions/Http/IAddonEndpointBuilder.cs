namespace Snugshelf.Addons.Abstractions.Http;

/// <summary>Declares an endpoint's request and response types for the addon's OpenAPI document.</summary>
public interface IAddonEndpointBuilder
{
    /// <summary>The endpoint answers <paramref name="statusCode"/> with a JSON body of <typeparamref name="T"/>.</summary>
    IAddonEndpointBuilder Produces<T>(int statusCode = 200);

    /// <summary>The endpoint reads a JSON body of <typeparamref name="T"/>.</summary>
    IAddonEndpointBuilder Accepts<T>();
}

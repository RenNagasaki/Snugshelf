namespace Snugshelf.Addons.Abstractions.Http;

/// <summary>Outgoing HTTP clients from the host's pooled handlers (host service); never create <see cref="HttpClient"/> handlers yourself.</summary>
public interface IAddonHttpClients
{
    /// <summary>A client for the logical <paramref name="name"/> (rule of <see cref="AddonNames"/>), kept apart per addon.</summary>
    HttpClient Create(string name);
}

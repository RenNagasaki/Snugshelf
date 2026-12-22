namespace Snugshelf.Core.Catalogue.Providers;

/// <summary>How a catalogue title id from a client is answered (D166).</summary>
public enum CatalogueTitleCheck
{
    /// <summary>A title id of a catalogue this server serves.</summary>
    Served,

    /// <summary>Malformed, or a key the provider can never have: 400 <c>discover.id_invalid</c>.</summary>
    Invalid,

    /// <summary>Well-formed, but no catalogue serves the provider: answered like an unknown title.</summary>
    NotServed,
}

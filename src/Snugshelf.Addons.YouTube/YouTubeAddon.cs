using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Security;

namespace Snugshelf.Addons.YouTube;

public sealed class YouTubeAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var firstParty = (IFirstPartyBuilder)builder;

        firstParty.AddLibraryType<YouTubeType>(YouTubeNames.LibraryType);
        // Registration order is the order inside the header, which stays byte-equal to the one before the addon.
        firstParty.AddLibraryCspSource(YouTubeNames.LibraryType, AddonCspDirective.ImgSrc, "i.ytimg.com");
        firstParty.AddLibraryCspSource(YouTubeNames.LibraryType, AddonCspDirective.ImgSrc, "yt3.ggpht.com");
        firstParty.AddLibraryCspSource(YouTubeNames.LibraryType, AddonCspDirective.ImgSrc, "yt3.googleusercontent.com");
        firstParty.AddLibraryCspSource(YouTubeNames.LibraryType, AddonCspDirective.FrameSrc, "www.youtube-nocookie.com");

        ClientRegistration.Register(firstParty);
        AccountRegistration.Register(firstParty);
        LibraryRegistration.Register(firstParty);
        FeedsRegistration.Register(firstParty);
        ViewsRegistration.Register(firstParty);
    }
}

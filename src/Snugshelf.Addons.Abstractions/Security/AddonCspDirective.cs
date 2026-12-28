namespace Snugshelf.Addons.Abstractions.Security;

/// <summary>The CSP directives an addon may extend (ADDONS.md 3 "CSP sources"); applied only to the addon's own pages, those of <c>AddLibraryCspSource</c> to every page.</summary>
public enum AddonCspDirective
{
    FrameSrc,
    ImgSrc,
    MediaSrc,
    ConnectSrc,
}

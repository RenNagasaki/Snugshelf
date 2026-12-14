namespace Snugshelf.Addons.Abstractions.Security;

/// <summary>The CSP directives an addon may extend (ADDONS.md 3 "CSP sources"); applied only to the addon's own pages.</summary>
public enum AddonCspDirective
{
    FrameSrc,
    ImgSrc,
    MediaSrc,
    ConnectSrc,
}

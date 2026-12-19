namespace Snugshelf.Core.Events;

/// <summary>Client event <c>sidebar-order</c>: the stored sidebar order of <see cref="UserId"/> (D150). Only the own user.</summary>
public sealed record SidebarOrderChangedEvent(Guid UserId, IReadOnlyList<string> Order) : IClientEvent
{
    public string EventType => ClientEventTypes.SidebarOrder;

    public object Data => new { order = Order };
}

/// <summary>Client event <c>home-carousel</c>: the stored home carousel choice of <see cref="UserId"/> (D152). Only the own user.</summary>
public sealed record HomeCarouselChangedEvent(Guid UserId, string Mode, IReadOnlyList<Guid> LibraryIds) : IClientEvent
{
    public string EventType => ClientEventTypes.HomeCarousel;

    public object Data => new { mode = Mode, libraryIds = LibraryIds };
}

/// <summary>
/// Client event <c>user-language</c>: the stored user language of <see cref="UserId"/> (D162, <c>null</c> = server default) and
/// the language that results from it. Only the own user.
/// </summary>
public sealed record UserLanguageChangedEvent(Guid UserId, string? Language, string EffectiveLanguage) : IClientEvent
{
    public string EventType => ClientEventTypes.UserLanguage;

    public object Data => new { language = Language, effectiveLanguage = EffectiveLanguage };
}

/// <summary>
/// Client event <c>theme-language</c>: the theme option of <see cref="UserId"/> changed (D162, <see cref="OwnLanguage"/>
/// = prefer theme music in the user language). Only the own user.
/// </summary>
public sealed record ThemeLanguageChangedEvent(Guid UserId, bool OwnLanguage) : IClientEvent
{
    public string EventType => ClientEventTypes.ThemeLanguage;

    public object Data => new { ownLanguage = OwnLanguage };
}

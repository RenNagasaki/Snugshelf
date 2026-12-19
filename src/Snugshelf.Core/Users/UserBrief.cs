namespace Snugshelf.Core.Users;

/// <summary>
/// Another user as every API shows them (D155): id, name and the signed avatar URL, <c>null</c> = initials. Built only
/// through <see cref="Avatars.IUserAvatarUrls"/>, so the URL form stays in one place.
/// </summary>
public sealed record UserBrief(Guid Id, string Name, string? AvatarUrl);

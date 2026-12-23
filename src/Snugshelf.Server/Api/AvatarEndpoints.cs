using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Snugshelf.Core.Avatars;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Appearance;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Avatars;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>Answer of <c>PUT /users/me/avatar</c>: the signed URL of the new avatar.</summary>
public sealed record OwnAvatarView(string? AvatarUrl);

/// <summary>
/// Avatars and the server logo (D155): the own avatar under <c>/users/me/avatar</c>, its signed anonymous <c>GET</c>
/// under <c>/users/{id}/avatar</c>, the logo under <c>/appearance/logo</c> (admins write, everyone reads unsigned).
/// Uploads are <c>multipart/form-data</c> with <c>file</c> and an optional crop rectangle <c>x</c>, <c>y</c>,
/// <c>width</c>, <c>height</c> in source pixels (all four or none; none = the largest centred rectangle).
/// </summary>
public static class AvatarEndpoints
{
    public const string NotFoundCode = "avatar.not_found";

    private const string UploadErrors = "413 avatar.too_large (over 10 MiB). 415 avatar.unsupported_type (not GIF, PNG or JPEG by its magic bytes; WebP is refused). "
        + "422 avatar.dimensions_too_large (a side over 4096 px), avatar.too_many_frames (over 600 frames or width x height x frames over 2.5e9), "
        + "avatar.unreadable (FFmpeg cannot read the file). 400 avatar.crop_invalid (crop outside the image or only part of x, y, width, height), "
        + "avatar.aspect_invalid. 503 avatar.busy (another upload is being processed, Retry-After).";

    private const string PrivateImmutable = "private, max-age=31536000, immutable";
    private const string PublicImmutable = "public, max-age=31536000, immutable";

    public static RouteGroupBuilder MapAvatarEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        var me = api.MapGroup("/users/me/avatar").WithTags("Account");
        me.MapPut("", SetOwnAsync)
            .WithName("setOwnAvatar")
            .WithSummary("Replace the own avatar: the upload is cropped (square, +-1 px) and scaled to 512x512; an animation stays animated "
                + "(animated WebP, or GIF when the server's FFmpeg has no animated WebP encoder), a still image becomes WebP. Returns the signed avatarUrl.")
            .WithDescription(UploadErrors + " Every user's avatarUrl is in GET /users/me, the users list and user detail.")
            .RequireAuthorization()
            .DisableAntiforgery()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        me.MapDelete("", DeleteOwnAsync)
            .WithName("deleteOwnAvatar")
            .WithSummary("Remove the own avatar; clients show the initials again.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        api.MapGet("/users/{id:guid}/avatar", GetUserAvatarAsync)
            .WithTags("Account")
            .WithName("getUserAvatar")
            .WithSummary("A user's avatar image. Use avatarUrl (v and st, image window), no header. Cache-Control: private, max-age=31536000, immutable.")
            .WithDescription("404 avatar.not_found: no avatar, another version, an invalid or expired signature or a missing file; clients fall back to the initials.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: "image/webp", additionalContentTypes: ["image/gif", "image/png"])
            .ProducesProblem(StatusCodes.Status404NotFound);

        var logo = api.MapGroup("/appearance/logo").WithTags("Appearance");
        logo.MapPut("", SetLogoAsync)
            .WithName("setServerLogo")
            .WithSummary("Replace the server logo shown top left and on the sign-in page: the upload is cropped (aspect 1:1 to 4:1) and scaled to a "
                + "height of 128 px, animation kept like avatars. Returns the appearance with logoUrl and logoAspect.")
            .WithDescription(UploadErrors)
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .DisableAntiforgery()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        logo.MapDelete("", DeleteLogoAsync)
            .WithName("deleteServerLogo")
            .WithSummary("Remove the server logo; clients show the product mark again. Returns the appearance.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        logo.MapGet("", GetLogoAsync)
            .WithName("getServerLogo")
            .WithSummary("The server logo image, readable without sign-in. Use logoUrl from GET /appearance (v = version). "
                + "Cache-Control: public, max-age=31536000, immutable.")
            .WithDescription("404 avatar.not_found: no logo, another version or a missing file; clients show the product mark.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: "image/webp", additionalContentTypes: ["image/gif", "image/png"])
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<Results<Ok<OwnAvatarView>, ProblemHttpResult>> SetOwnAsync(
        IFormFile? file, [FromForm] int? x, [FromForm] int? y, [FromForm] int? width, [FromForm] int? height,
        ClaimsPrincipal user, HttpContext context, UserAvatarService avatars, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        if (Validate(file, x, y, width, height, out var crop) is { } invalid)
            return invalid;
        await using var content = file!.OpenReadStream();
        var result = await avatars.SetOwnAsync(userId, content, crop, cancellationToken);
        return result.ErrorCode is { } code ? Problem(context, code, AvatarTargetKind.User) : TypedResults.Ok(new OwnAvatarView(result.AvatarUrl));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteOwnAsync(
        ClaimsPrincipal user, HttpContext context, UserAvatarService avatars, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var result = await avatars.DeleteOwnAsync(userId, cancellationToken);
        return result.ErrorCode is { } code ? Problem(context, code, AvatarTargetKind.User) : TypedResults.NoContent();
    }

    private static async Task<Results<PhysicalFileHttpResult, ProblemHttpResult>> GetUserAvatarAsync(
        Guid id, string? v, string? st, HttpContext context, UserAvatarService avatars, CancellationToken cancellationToken)
    {
        if (await avatars.OpenAsync(id, v, st, cancellationToken) is not { } file)
            return NotFound();
        context.Response.Headers.CacheControl = PrivateImmutable;
        return TypedResults.PhysicalFile(file.Path, file.ContentType);
    }

    private static async Task<Results<Ok<AppearanceView>, ProblemHttpResult>> SetLogoAsync(
        IFormFile? file, [FromForm] int? x, [FromForm] int? y, [FromForm] int? width, [FromForm] int? height,
        HttpContext context, AppearanceService appearance, CancellationToken cancellationToken)
    {
        if (Validate(file, x, y, width, height, out var crop) is { } invalid)
            return invalid;
        await using var content = file!.OpenReadStream();
        var (view, error) = await appearance.SetLogoAsync(content, crop, cancellationToken);
        return view is not null ? TypedResults.Ok(view) : Problem(context, error!, AvatarTargetKind.Logo);
    }

    private static async Task<Ok<AppearanceView>> DeleteLogoAsync(AppearanceService appearance, CancellationToken cancellationToken) =>
        TypedResults.Ok(await appearance.DeleteLogoAsync(cancellationToken));

    private static async Task<Results<PhysicalFileHttpResult, ProblemHttpResult>> GetLogoAsync(
        string? v, HttpContext context, AppearanceService appearance, CancellationToken cancellationToken)
    {
        if (await appearance.OpenLogoAsync(v, cancellationToken) is not { } file)
            return NotFound();
        context.Response.Headers.CacheControl = PublicImmutable;
        return TypedResults.PhysicalFile(file.Path, file.ContentType);
    }

    private static ProblemHttpResult? Validate(IFormFile? file, int? x, int? y, int? width, int? height, out AvatarCrop? crop)
    {
        crop = null;
        if (file is null)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "Send the image as the form field 'file'.",
                text: ProblemText.Of("problems.request.invalid.avatars_file_missing"));
        if (x is null && y is null && width is null && height is null)
            return null;
        if (x is not { } left || y is not { } top || width is not { } w || height is not { } h)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, AvatarErrors.CropInvalid, "Send all of x, y, width and height, or none.",
                text: ProblemText.Of("problems.avatar.crop_invalid.incomplete"));
        crop = new AvatarCrop(left, top, w, h);
        return null;
    }

    private static ProblemHttpResult NotFound() =>
        ApiProblem.Create(StatusCodes.Status404NotFound, NotFoundCode, "No such avatar.");

    private static ProblemHttpResult Problem(HttpContext context, string code, AvatarTargetKind target)
    {
        var (status, title) = code switch
        {
            AvatarErrors.TooLarge => (StatusCodes.Status413PayloadTooLarge, "The image is larger than 10 MiB."),
            AvatarErrors.UnsupportedType => (StatusCodes.Status415UnsupportedMediaType, "The image must be GIF, PNG or JPEG."),
            AvatarErrors.DimensionsTooLarge => (StatusCodes.Status422UnprocessableEntity, "A side of the image is larger than 4096 px."),
            AvatarErrors.TooManyFrames => (StatusCodes.Status422UnprocessableEntity, "The animation has too many frames for its size."),
            AvatarErrors.Unreadable => (StatusCodes.Status422UnprocessableEntity, "The image cannot be read."),
            AvatarErrors.CropInvalid => (StatusCodes.Status400BadRequest, "The crop rectangle lies outside the image."),
            AvatarErrors.AspectInvalid => (StatusCodes.Status400BadRequest, "The crop rectangle has the wrong aspect."),
            AvatarErrors.Busy => (StatusCodes.Status503ServiceUnavailable, "Another image is being processed."),
            UserAvatarService.SignedOut => (StatusCodes.Status401Unauthorized, "The sign-in is no longer valid."),
            _ => (StatusCodes.Status500InternalServerError, "The image could not be stored."),
        };
        if (status == StatusCodes.Status503ServiceUnavailable)
            ApiProblem.SetRetryAfter(context.Response, TimeSpan.FromSeconds(5));
        return Text(code, target) is { } text ? ApiProblem.Create(status, code, title, text: text) : ApiProblem.Create(status, code, title);
    }

    /// <summary>The site text of a code whose limit or rule the default does not name; <c>null</c> = the default text.</summary>
    private static ProblemText? Text(string code, AvatarTargetKind target) => code switch
    {
        AvatarErrors.TooLarge => ProblemText.Of("problems.avatar.too_large.limit", ("megabytes", AvatarRules.MaxBytes / (1024 * 1024))),
        AvatarErrors.DimensionsTooLarge => ProblemText.Of("problems.avatar.dimensions_too_large.limit", ("pixels", AvatarRules.MaxSide)),
        AvatarErrors.AspectInvalid when target == AvatarTargetKind.Logo =>
            ProblemText.Of("problems.avatar.aspect_invalid.logo", ("maxRatio", (int)AvatarRules.MaxLogoAspect)),
        AvatarErrors.AspectInvalid => ProblemText.Of("problems.avatar.aspect_invalid.square"),
        _ => null,
    };
}

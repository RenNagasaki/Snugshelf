using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Avatars;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using Snugshelf.Server.Appearance;
using Snugshelf.Server.Avatars;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Users;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.IntegrationTests.Avatars;

/// <summary>
/// User avatars and the server logo (D155) on both providers with the real FFmpeg: upload with crop, animation kept,
/// limits refused with their codes, delete, signed and unsigned reads, the orphan step.
/// </summary>
public sealed class AvatarTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpResponseMessage> UploadAsync(ItemHost host, string path, byte[] bytes, AuthenticationHeaderValue auth,
        AvatarCrop? crop = null)
    {
        using var content = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", "upload" } };
        if (crop is not null)
        {
            content.Add(new StringContent(crop.X.ToString(System.Globalization.CultureInfo.InvariantCulture)), "x");
            content.Add(new StringContent(crop.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)), "y");
            content.Add(new StringContent(crop.Width.ToString(System.Globalization.CultureInfo.InvariantCulture)), "width");
            content.Add(new StringContent(crop.Height.ToString(System.Globalization.CultureInfo.InvariantCulture)), "height");
        }
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1" + path) { Content = content };
        request.Headers.Authorization = auth;
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<HttpResponseMessage> SendAsync(ItemHost host, HttpMethod method, string url, AuthenticationHeaderValue? auth)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = auth;
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<string?> AvatarFileAsync(ItemHost host, Guid user)
    {
        await using var db = await host.ContextAsync();
        return await db.Users.AsNoTracking().Where(u => u.Id == user).Select(u => u.AvatarFile).SingleAsync(Ct);
    }

    private static string Root(ItemHost host) => host.Host.Services.GetRequiredService<AvatarStore>().Root;

    private static async Task<(byte[] Bytes, string Extension, HttpResponseMessage Response)> DownloadAsync(ItemHost host, string relativeUrl)
    {
        var response = await SendAsync(host, HttpMethod.Get, "/" + relativeUrl, auth: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var extension = response.Content.Headers.ContentType!.MediaType!["image/".Length..];
        return (await response.Content.ReadAsByteArrayAsync(Ct), extension, response);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_animated_gif_stays_animated_as_a_512_square(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        using var response = await UploadAsync(host, "/users/me/avatar", AvatarFixtures.AnimatedGif, TestAuth.User(user), new AvatarCrop(8, 0, 32, 32));

        var view = await host.ReadAsync<OwnAvatarView>(response);
        var file = await AvatarFileAsync(host, user);
        Assert.Matches($"^user-{user:D}-[0-9a-f]{{8}}\\.(webp|gif)$", file);
        Assert.StartsWith($"api/v1/users/{user}/avatar?v={AvatarFileNames.Version(file)}&st=", view.AvatarUrl, StringComparison.Ordinal);
        var (bytes, extension, download) = await DownloadAsync(host, view.AvatarUrl!);
        Assert.Equal(Path.GetExtension(file!)[1..], extension);
        Assert.Equal((true, false, TimeSpan.FromSeconds(31536000), true), CacheControl(download));
        var (width, height, frames) = await ImageFacts.ReadAsync(bytes, extension, Ct);
        Assert.Equal((512, 512), (width, height));
        Assert.True(frames > 1, $"{frames} frame(s)");
        var me = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, "/users/me", userId: user));
        Assert.Equal(view.AvatarUrl, me.AvatarUrl);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_png_becomes_a_still_512_square_and_replaces_the_old_file(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        using var first = await UploadAsync(host, "/users/me/avatar", AvatarFixtures.AnimatedGif, TestAuth.User(user));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var old = await AvatarFileAsync(host, user);

        using var second = await UploadAsync(host, "/users/me/avatar", AvatarFixtures.Png, TestAuth.User(user), new AvatarCrop(16, 0, 32, 32));

        var view = await host.ReadAsync<OwnAvatarView>(second);
        var file = await AvatarFileAsync(host, user);
        Assert.Matches("\\.(webp|png)$", file);
        Assert.NotEqual(old, file);
        Assert.False(File.Exists(Path.Combine(Root(host), old!)));
        var (bytes, extension, _) = await DownloadAsync(host, view.AvatarUrl!);
        Assert.Equal((512, 512, 1), await ImageFacts.ReadAsync(bytes, extension, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_3_to_1_logo_gets_height_128_and_is_readable_without_sign_in(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);

        using var response = await UploadAsync(host, "/appearance/logo", AvatarFixtures.Png, TestAuth.Admin(host.AdminId), new AvatarCrop(0, 8, 48, 16));

        var view = await host.ReadAsync<AppearanceView>(response);
        Assert.Equal(3, view.LogoAspect);
        var read = await host.ReadAsync<AppearanceView>(await SendAsync(host, HttpMethod.Get, "/api/v1/appearance", auth: null));
        Assert.Equal(view.LogoUrl, read.LogoUrl);
        Assert.Matches("^api/v1/appearance/logo\\?v=[0-9a-f]{8}$", read.LogoUrl);
        var (bytes, extension, download) = await DownloadAsync(host, read.LogoUrl!);
        Assert.Equal((false, true, TimeSpan.FromSeconds(31536000), true), CacheControl(download));
        Assert.Equal((384, 128, 1), await ImageFacts.ReadAsync(bytes, extension, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Only_admins_replace_the_logo(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        using var response = await UploadAsync(host, "/appearance/logo", AvatarFixtures.Png, TestAuth.User(user));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null((await host.ReadAsync<AppearanceView>(await SendAsync(host, HttpMethod.Get, "/api/v1/appearance", auth: null))).LogoUrl);
    }

    public static TheoryData<DatabaseKind, string, HttpStatusCode, string> RefusedUploads()
    {
        var data = new TheoryData<DatabaseKind, string, HttpStatusCode, string>();
        foreach (var kind in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
        {
            data.Add(kind, "eleven-mib", HttpStatusCode.RequestEntityTooLarge, AvatarErrors.TooLarge);
            data.Add(kind, "svg", HttpStatusCode.UnsupportedMediaType, AvatarErrors.UnsupportedType);
            data.Add(kind, "webp", HttpStatusCode.UnsupportedMediaType, AvatarErrors.UnsupportedType);
            data.Add(kind, "4097-px", HttpStatusCode.UnprocessableEntity, AvatarErrors.DimensionsTooLarge);
            data.Add(kind, "601-frames", HttpStatusCode.UnprocessableEntity, AvatarErrors.TooManyFrames);
            data.Add(kind, "truncated", HttpStatusCode.UnprocessableEntity, AvatarErrors.Unreadable);
            data.Add(kind, "crop-outside", HttpStatusCode.BadRequest, AvatarErrors.CropInvalid);
            data.Add(kind, "crop-partial", HttpStatusCode.BadRequest, AvatarErrors.CropInvalid);
            data.Add(kind, "not-square", HttpStatusCode.BadRequest, AvatarErrors.AspectInvalid);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(RefusedUploads))]
    public async Task Refused_uploads_answer_their_code_and_change_nothing(DatabaseKind kind, string upload, HttpStatusCode status, string code)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var auth = TestAuth.User(user);

        using var response = upload switch
        {
            "eleven-mib" => await UploadAsync(host, "/users/me/avatar", AvatarFixtures.ElevenMiB(), auth),
            "svg" => await UploadAsync(host, "/users/me/avatar", AvatarFixtures.NotAnImage, auth),
            "webp" => await UploadAsync(host, "/users/me/avatar", AvatarFixtures.StillWebp, auth),
            "4097-px" => await UploadAsync(host, "/users/me/avatar", await WidePngAsync(), auth),
            "601-frames" => await UploadAsync(host, "/users/me/avatar", AvatarFixtures.GifWithFrames(601), auth),
            "truncated" => await UploadAsync(host, "/users/me/avatar", AvatarFixtures.TruncatedGif, auth),
            "crop-outside" => await UploadAsync(host, "/users/me/avatar", AvatarFixtures.Png, auth, new AvatarCrop(20, 0, 32, 32)),
            "crop-partial" => await PartialCropAsync(host, auth),
            "not-square" => await UploadAsync(host, "/users/me/avatar", AvatarFixtures.Png, auth, new AvatarCrop(0, 0, 40, 32)),
            _ => throw new ArgumentOutOfRangeException(nameof(upload)),
        };

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, await ItemHost.CodeAsync(response));
        Assert.Null(await AvatarFileAsync(host, user));
        Assert.Empty(Directory.Exists(Root(host)) ? Directory.EnumerateFiles(Root(host)) : []);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_animation_within_600_frames_is_accepted(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        using var response = await UploadAsync(host, "/users/me/avatar", AvatarFixtures.GifWithFrames(600), TestAuth.User(user));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(await AvatarFileAsync(host, user));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_clears_file_and_field_for_avatar_and_logo(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        using (var avatar = await UploadAsync(host, "/users/me/avatar", AvatarFixtures.Png, TestAuth.User(user)))
            Assert.Equal(HttpStatusCode.OK, avatar.StatusCode);
        using (var logo = await UploadAsync(host, "/appearance/logo", AvatarFixtures.Png, TestAuth.Admin(host.AdminId)))
            Assert.Equal(HttpStatusCode.OK, logo.StatusCode);
        var logoUrl = (await host.ReadAsync<AppearanceView>(await SendAsync(host, HttpMethod.Get, "/api/v1/appearance", auth: null))).LogoUrl!;
        Assert.Equal(2, Directory.EnumerateFiles(Root(host)).Count());

        using var deletedAvatar = await SendAsync(host, HttpMethod.Delete, "/api/v1/users/me/avatar", TestAuth.User(user));
        using var deletedLogo = await SendAsync(host, HttpMethod.Delete, "/api/v1/appearance/logo", TestAuth.Admin(host.AdminId));

        Assert.Equal(HttpStatusCode.NoContent, deletedAvatar.StatusCode);
        var view = await host.ReadAsync<AppearanceView>(deletedLogo);
        Assert.Equal((null, null), (view.LogoUrl, view.LogoAspect));
        Assert.Null(await AvatarFileAsync(host, user));
        Assert.Null((await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, "/users/me", userId: user))).AvatarUrl);
        Assert.Empty(Directory.EnumerateFiles(Root(host)));
        using var gone = await SendAsync(host, HttpMethod.Get, "/" + logoUrl, auth: null);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal(AvatarEndpoints.NotFoundCode, await ItemHost.CodeAsync(gone));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_wrong_signature_an_old_version_or_a_missing_file_is_404(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        using var first = await UploadAsync(host, "/users/me/avatar", AvatarFixtures.AnimatedGif, TestAuth.User(user));
        var oldUrl = (await host.ReadAsync<OwnAvatarView>(first)).AvatarUrl!;
        using var second = await UploadAsync(host, "/users/me/avatar", AvatarFixtures.Png, TestAuth.User(user));
        var url = (await host.ReadAsync<OwnAvatarView>(second)).AvatarUrl!;
        using var otherUpload = await UploadAsync(host, "/users/me/avatar", AvatarFixtures.Png, TestAuth.User(other));
        var otherToken = (await host.ReadAsync<OwnAvatarView>(otherUpload)).AvatarUrl!.Split("&st=")[1];

        string[] refused =
        [
            oldUrl,
            url.Split("&st=")[0] + "&st=" + otherToken,
            url.Split("&st=")[0],
            url.Replace(user.ToString(), other.ToString(), StringComparison.Ordinal),
        ];
        foreach (var candidate in refused)
        {
            using var response = await SendAsync(host, HttpMethod.Get, "/" + candidate, auth: null);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, candidate);
        }

        File.Delete(Path.Combine(Root(host), (await AvatarFileAsync(host, user))!));
        using var missing = await SendAsync(host, HttpMethod.Get, "/" + url, auth: null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_users_list_and_detail_carry_the_avatar_url(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        using var upload = await UploadAsync(host, "/users/me/avatar", AvatarFixtures.Png, TestAuth.User(user));
        var url = (await host.ReadAsync<OwnAvatarView>(upload)).AvatarUrl!;

        var list = await host.ReadAsync<List<UserView>>(await host.SendAsync(HttpMethod.Get, "/users"));
        var detail = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, $"/users/{user}"));

        Assert.Equal(url.Split("&st=")[0], list.Single(u => u.Id == user).AvatarUrl!.Split("&st=")[0]);
        Assert.Null(list.Single(u => u.Id == host.AdminId).AvatarUrl);
        Assert.Equal(url.Split("&st=")[0], detail.AvatarUrl!.Split("&st=")[0]);
        var (bytes, extension, _) = await DownloadAsync(host, detail.AvatarUrl!);
        Assert.Equal((512, 512, 1), await ImageFacts.ReadAsync(bytes, extension, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_orphan_step_removes_old_unreferenced_files_only(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        using (var avatar = await UploadAsync(host, "/users/me/avatar", AvatarFixtures.Png, TestAuth.User(user)))
            Assert.Equal(HttpStatusCode.OK, avatar.StatusCode);
        using (var logo = await UploadAsync(host, "/appearance/logo", AvatarFixtures.Png, TestAuth.Admin(host.AdminId)))
            Assert.Equal(HttpStatusCode.OK, logo.StatusCode);
        var store = host.Host.Services.GetRequiredService<AvatarStore>();
        var invitation = new Invitation { CodeHash = "hash-" + Guid.NewGuid().ToString("N"), CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(7) };
        var preset = await store.CopyAsync((await AvatarFileAsync(host, user))!, new AvatarTarget(AvatarTargetKind.InvitationPreset, invitation.Id), Ct);
        invitation.PresetAvatarFile = preset;
        await using (var db = await host.ContextAsync())
        {
            db.Invitations.Add(invitation);
            await db.SaveChangesAsync(Ct);
        }
        var now = DateTimeOffset.UtcNow;
        var orphan = Path.Combine(store.Root, "user-" + Guid.NewGuid().ToString("D") + "-0a1b2c3d.webp");
        var upload = Path.Combine(store.Root, ".upload-" + Guid.NewGuid().ToString("N"));
        var young = Path.Combine(store.Root, "logo-ffffffff.webp");
        foreach (var path in new[] { orphan, upload, young })
            await File.WriteAllBytesAsync(path, [1], Ct);
        foreach (var path in Directory.EnumerateFiles(store.Root).Where(p => p != young))
            File.SetLastWriteTimeUtc(path, (now - TimeSpan.FromHours(2)).UtcDateTime);
        var step = host.Host.Services.GetServices<IHousekeepingStep>().Single(s => s.Name == "avatars");

        HousekeepingStepResult result;
        await using (var db = await host.ContextAsync())
            result = await step.RunAsync(db, new HousekeepingContext(now), Ct);
        result.AfterCommit!.Committed();

        Assert.Equal(2, result.Deleted);
        Assert.False(File.Exists(orphan));
        Assert.False(File.Exists(upload));
        Assert.True(File.Exists(young));
        Assert.True(File.Exists(Path.Combine(store.Root, preset!)));
        Assert.True(File.Exists(Path.Combine(store.Root, (await AvatarFileAsync(host, user))!)));
        await using var check = await host.ContextAsync();
        var logoFile = await check.Appearance.AsNoTracking().Select(a => a.LogoFile).SingleAsync(Ct);
        Assert.True(File.Exists(Path.Combine(store.Root, logoFile!)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Copying_for_an_invitation_keeps_content_and_version(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        using (var avatar = await UploadAsync(host, "/users/me/avatar", AvatarFixtures.Png, TestAuth.User(user)))
            Assert.Equal(HttpStatusCode.OK, avatar.StatusCode);
        var store = host.Host.Services.GetRequiredService<AvatarStore>();
        var source = (await AvatarFileAsync(host, user))!;
        var invitation = Guid.CreateVersion7();

        var copy = await store.CopyAsync(source, new AvatarTarget(AvatarTargetKind.InvitationPreset, invitation), Ct);
        var gone = await store.CopyAsync("user-" + Guid.NewGuid().ToString("D") + "-0a1b2c3d.webp", new AvatarTarget(AvatarTargetKind.User, user), Ct);

        Assert.Equal($"invite-{invitation:D}-{AvatarFileNames.Version(source)}{Path.GetExtension(source)}", copy);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(store.Root, source), Ct), await File.ReadAllBytesAsync(Path.Combine(store.Root, copy!), Ct));
        Assert.Null(gone);
    }

    private static (bool Private, bool Public, TimeSpan? MaxAge, bool Immutable) CacheControl(HttpResponseMessage response)
    {
        var header = response.Headers.CacheControl!;
        return (header.Private, header.Public, header.MaxAge, header.Extensions.Any(e => e.Name == "immutable"));
    }

    private static async Task<byte[]> WidePngAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"snugshelf-wide-{Guid.NewGuid():N}.png");
        try
        {
            var result = await FfmpegTools.RunAsync(FfmpegTools.Ffmpeg!,
                ["-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=c=red:s=4097x2:d=1", "-frames:v", "1", "-c:v", "png", "-f", "image2", "-y", path],
                TimeSpan.FromSeconds(30), Ct);
            Assert.True(result.ExitCode == 0, result.Errors);
            return await File.ReadAllBytesAsync(path, Ct);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task<HttpResponseMessage> PartialCropAsync(ItemHost host, AuthenticationHeaderValue auth)
    {
        using var content = new MultipartFormDataContent { { new ByteArrayContent(AvatarFixtures.Png), "file", "upload" }, { new StringContent("4"), "x" } };
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/users/me/avatar") { Content = content };
        request.Headers.Authorization = auth;
        return await host.Client.SendAsync(request, Ct);
    }
}

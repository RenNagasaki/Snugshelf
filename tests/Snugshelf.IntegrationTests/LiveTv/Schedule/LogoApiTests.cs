using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;
using Snugshelf.Streaming.LiveTv.Schedule.Api;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// Channel logo (plan <c>m6-schedule</c> T5, acceptance "Channel API rules" logo part): PNG and WebP by header, 413 above
/// 1 MiB or 1024 px, 415 for anything else, the stored file and hash, the anonymous signed GET with its
/// <c>Cache-Control</c>, replace and delete removing the old file, and the body read stopping at 1 MiB plus one byte.
/// Both providers.
/// </summary>
public sealed class LogoApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A PNG header (signature, IHDR) of the given size; the header is all the server reads.</summary>
    public static byte[] Png(int width, int height, int totalLength = 0)
    {
        var bytes = new byte[Math.Max(33, totalLength)];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), (uint)height);
        bytes[24] = 8;
        bytes[25] = 6;
        return bytes;
    }

    /// <summary>A WebP header with a <c>VP8X</c> chunk of the given canvas size.</summary>
    public static byte[] WebP(int width, int height)
    {
        var bytes = new byte[30];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 22);
        "WEBPVP8X"u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 10);
        bytes[24] = (byte)(width - 1);
        bytes[25] = (byte)((width - 1) >> 8);
        bytes[26] = (byte)((width - 1) >> 16);
        bytes[27] = (byte)(height - 1);
        bytes[28] = (byte)((height - 1) >> 8);
        bytes[29] = (byte)((height - 1) >> 16);
        return bytes;
    }

    private static async Task<HttpResponseMessage> PutAsync(LiveTvApiRig rig, Guid channelId, byte[] body, string contentType = "image/png")
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/channels/{channelId}/logo")
        {
            Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue(contentType) } },
        };
        request.Headers.Authorization = TestAuth.Admin(rig.AdminId);
        return await rig.Host.Client.SendAsync(request, Ct);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Upload_stores_the_file_serves_it_signed_and_replace_and_delete_remove_old_files(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var channel = await rig.CreateChannelAsync();
        var files = rig.Service<ChannelLogoFiles>();
        var png = Png(1024, 512, 200);
        rig.ClearRecorded();

        var first = await rig.ReadAsync<LogoResult>(await PutAsync(rig, channel.Id, png));
        var served = await rig.Host.Client.GetAsync("/" + first.LogoUrl, Ct);
        var stored = await rig.ChannelAsync(channel.Id);
        var pngPath = files.PathOf(channel.Id, Hash(png), "png");

        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal("image/png", served.Content.Headers.ContentType!.MediaType);
        Assert.Equal("private, max-age=31536000, immutable", served.Headers.NonValidated["Cache-Control"].ToString());
        Assert.Equal(png, await served.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(Hash(png), stored.LogoHash);
        Assert.True(File.Exists(pngPath));
        Assert.Equal(ChannelChange.Updated, Assert.Single(rig.Events).Change);
        var view = await rig.ReadAsync<ChannelView>(await rig.SendAsync(HttpMethod.Get, $"/channels/{channel.Id}"));
        Assert.StartsWith($"api/v1/channels/{channel.Id}/logo?v={Hash(png)}&st=", view.LogoUrl, StringComparison.Ordinal);

        var webp = WebP(1024, 1024);
        var second = await rig.ReadAsync<LogoResult>(await PutAsync(rig, channel.Id, webp, "image/webp"));
        var servedWebP = await rig.Host.Client.GetAsync("/" + second.LogoUrl, Ct);
        var oldUrl = await LiveTvApiRig.ProblemAsync(await rig.Host.Client.GetAsync("/" + first.LogoUrl, Ct));

        Assert.Equal("image/webp", servedWebP.Content.Headers.ContentType!.MediaType);
        Assert.False(File.Exists(pngPath));
        Assert.True(File.Exists(files.PathOf(channel.Id, Hash(webp), "webp")));
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound, (string?)null), oldUrl);

        var deleted = await rig.SendAsync(HttpMethod.Delete, $"/channels/{channel.Id}/logo");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Null((await rig.ChannelAsync(channel.Id)).LogoHash);
        Assert.False(File.Exists(files.PathOf(channel.Id, Hash(webp), "webp")));
        Assert.Empty(Directory.GetFiles(files.Root));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Size_and_format_limits_answer_413_and_415_and_keep_the_channel_unchanged(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var channel = await rig.CreateChannelAsync();

        var exactlyMax = await PutAsync(rig, channel.Id, Png(16, 16, LiveTvChannelService.MaxLogoBytes));
        var hashAtMax = (await rig.ChannelAsync(channel.Id)).LogoHash;
        var tooBig = await LiveTvApiRig.ProblemAsync(await PutAsync(rig, channel.Id, Png(16, 16, LiveTvChannelService.MaxLogoBytes + 1)));
        var tooWide = await LiveTvApiRig.ProblemAsync(await PutAsync(rig, channel.Id, Png(1025, 10)));
        var tooHigh = await LiveTvApiRig.ProblemAsync(await PutAsync(rig, channel.Id, WebP(10, 1025), "image/webp"));
        var jpeg = await LiveTvApiRig.ProblemAsync(await PutAsync(rig, channel.Id, [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[40]]));
        var jpegType = await PutAsync(rig, channel.Id, Png(8, 8), "image/jpeg");
        var empty = await LiveTvApiRig.ProblemAsync(await PutAsync(rig, channel.Id, []));

        Assert.Equal(HttpStatusCode.OK, exactlyMax.StatusCode);
        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, LiveTvErrors.LogoTooLarge, (string?)null), tooBig);
        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, LiveTvErrors.LogoTooLarge, (string?)null), tooWide);
        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, LiveTvErrors.LogoTooLarge, (string?)null), tooHigh);
        Assert.Equal((HttpStatusCode.UnsupportedMediaType, LiveTvErrors.LogoUnsupported, (string?)null), jpeg);
        Assert.Equal((HttpStatusCode.UnsupportedMediaType, LiveTvErrors.LogoUnsupported, (string?)null), empty);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, jpegType.StatusCode);
        Assert.Equal(hashAtMax, (await rig.ChannelAsync(channel.Id)).LogoHash);
        Assert.Single(Directory.GetFiles(rig.Service<ChannelLogoFiles>().Root));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Anonymous_get_needs_a_valid_signature_the_current_hash_and_an_active_signer(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var channel = await rig.CreateChannelAsync();
        var png = Png(8, 8);
        await rig.ReadAsync<LogoResult>(await PutAsync(rig, channel.Id, png));
        var files = rig.Service<ChannelLogoFiles>();
        var disabled = await rig.UserAsync(disabled: true);

        var unsigned = await LiveTvApiRig.ProblemAsync(await rig.Host.Client.GetAsync($"/api/v1/channels/{channel.Id}/logo?v={Hash(png)}&st=x", Ct));
        var wrongHash = await LiveTvApiRig.ProblemAsync(await rig.Host.Client.GetAsync("/" + files.UrlFor(rig.AdminId, 0, channel.Id, new string('b', 64)), Ct));
        var disabledSigner = await LiveTvApiRig.ProblemAsync(await rig.Host.Client.GetAsync("/" + files.UrlFor(disabled, 0, channel.Id, Hash(png)), Ct));
        var otherChannel = await LiveTvApiRig.ProblemAsync(await rig.Host.Client.GetAsync(
            "/" + files.UrlFor(rig.AdminId, 0, channel.Id, Hash(png)).Replace(channel.Id.ToString(), Guid.CreateVersion7().ToString(), StringComparison.Ordinal), Ct));
        var valid = await rig.Host.Client.GetAsync("/" + files.UrlFor(rig.AdminId, 0, channel.Id, Hash(png)), Ct);

        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound, (string?)null), unsigned);
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound, (string?)null), wrongHash);
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound, (string?)null), disabledSigner);
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound, (string?)null), otherChannel);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
    }

    private sealed class CountingStream(long length) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - BytesRead);
            Array.Clear(buffer, offset, n);
            BytesRead += n;
            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Body_read_stops_at_one_mebibyte_plus_one_byte(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var channel = await rig.CreateChannelAsync();
        var body = new CountingStream(5L * 1024 * 1024);

        var result = await rig.Service<ILiveTvChannels>().SetLogoAsync(ItemViewer.Admin(rig.AdminId), channel.Id, body, "image/png", Ct);

        Assert.Equal(LiveTvErrors.LogoTooLarge, result.Code);
        Assert.Equal(LiveTvChannelService.MaxLogoBytes + 1, body.BytesRead);
        await using var lease = await rig.ContextAsync();
        Assert.Null(await lease.Db.Channels.Where(c => c.Id == channel.Id).Select(c => c.LogoHash).SingleAsync(Ct));
    }
}

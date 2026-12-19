using System.Globalization;
using System.Security.Cryptography;
using Snugshelf.Core.Avatars;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Security;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.Server.Avatars;

/// <summary>
/// The avatar folder <c>{Paths:Config}/avatars</c> (D155). Only plain file names of this folder are accepted, never a
/// path. An upload is copied to a temp file (at most <see cref="AvatarRules.MaxBytes"/>), sniffed by its magic bytes,
/// probed and processed by FFmpeg into a temp output, then moved to its final name; one processing at a time within
/// <see cref="ProcessingTimeout"/>.
/// </summary>
public sealed partial class AvatarStore(SnugshelfSettings settings, ILogger<AvatarStore> logger) : IAvatarStore, IDisposable
{
    public const string FolderName = "avatars";

    public static readonly TimeSpan ProcessingTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long an upload waits for the one processing slot before it gets <see cref="AvatarErrors.Busy"/>.</summary>
    public static readonly TimeSpan SlotWait = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _slot = new(1, 1);

    private readonly Lazy<Task<AvatarCodecs>> _codecs = new(ProbeCodecsAsync);

    public string Root => Path.Combine(settings.Paths.Config, FolderName);

    public async Task<AvatarResult> SaveAsync(AvatarTarget target, Stream source, AvatarCrop? crop, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        if (target.Kind != AvatarTargetKind.Logo && target.OwnerId is null)
            throw new ArgumentException("A user or invitation avatar needs its owner id.", nameof(target));
        Directory.CreateDirectory(Root);
        var upload = TempPath("upload");
        var outputStem = TempPath("output");
        string? output = null;
        try
        {
            var (length, head) = await CopyLimitedAsync(source, upload, cancellationToken).ConfigureAwait(false);
            if (length > AvatarRules.MaxBytes)
                return AvatarResult.Fail(AvatarErrors.TooLarge);
            if (AvatarRules.Sniff(head) is not { } type)
                return AvatarResult.Fail(AvatarErrors.UnsupportedType);
            if (FfmpegTools.Ffmpeg is not { } ffmpeg || FfmpegTools.Ffprobe is not { } ffprobe)
            {
                LogFfmpegMissing(logger);
                return AvatarResult.Fail(AvatarErrors.Unreadable);
            }
            if (!await _slot.WaitAsync(SlotWait, cancellationToken).ConfigureAwait(false))
                return AvatarResult.Fail(AvatarErrors.Busy);
            try
            {
                var deadline = DateTimeOffset.UtcNow + ProcessingTimeout;
                var codecs = await _codecs.Value.ConfigureAwait(false);
                var demuxer = AvatarFfmpeg.Demuxer(type);
                var probe = await FfmpegTools.RunAsync(ffprobe, AvatarFfmpeg.ProbeArguments(demuxer, upload), Remaining(deadline), cancellationToken)
                    .ConfigureAwait(false);
                if (probe.ExitCode != 0 || AvatarFfmpeg.ParseProbe(probe.Output) is not { } info)
                {
                    LogUnreadable(logger, "ffprobe", probe.ExitCode, probe.Errors);
                    return AvatarResult.Fail(AvatarErrors.Unreadable);
                }
                if (AvatarRules.CheckLimits(info) is { } limit)
                    return AvatarResult.Fail(limit);
                var (applied, cropError) = AvatarRules.ResolveCrop(target.Kind, info, crop);
                if (applied is null)
                    return AvatarResult.Fail(cropError!);
                var command = AvatarFfmpeg.Process(demuxer, upload, outputStem, target.Kind, applied, info.Frames > 1, codecs);
                output = command.Output;
                var run = await FfmpegTools.RunAsync(ffmpeg, command.Arguments, Remaining(deadline), cancellationToken).ConfigureAwait(false);
                if (run.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
                {
                    LogUnreadable(logger, "ffmpeg", run.ExitCode, run.Errors);
                    return AvatarResult.Fail(AvatarErrors.Unreadable);
                }
                var name = AvatarFileNames.For(target, await Sha8Async(output, cancellationToken).ConfigureAwait(false), command.Extension);
                File.Move(output, Path.Combine(Root, name), overwrite: true);
                return AvatarResult.Ok(name, (double)applied.Width / applied.Height);
            }
            finally
            {
                _slot.Release();
            }
        }
        finally
        {
            TryDelete(upload);
            if (output is not null)
                TryDelete(output);
        }
    }

    public async Task<string?> CopyAsync(string fileName, AvatarTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Resolve(fileName) is not { } source || AvatarFileNames.Version(fileName) is not { } version)
            return null;
        var name = AvatarFileNames.For(target, version, Path.GetExtension(fileName)[1..]);
        if (name == fileName)
            return name;
        var temp = TempPath("copy");
        try
        {
            await using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous))
            await using (var to = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                await from.CopyToAsync(to, cancellationToken).ConfigureAwait(false);
            File.Move(temp, Path.Combine(Root, name), overwrite: true);
            return name;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        finally
        {
            TryDelete(temp);
        }
    }

    public string? Resolve(string? fileName)
    {
        if (!IsFileName(fileName))
            return null;
        var path = Path.Combine(Root, fileName!);
        return File.Exists(path) ? path : null;
    }

    public void Delete(string? fileName)
    {
        if (!IsFileName(fileName))
            return;
        TryDelete(Path.Combine(Root, fileName!));
    }

    public void Dispose() => _slot.Dispose();

    internal static bool IsFileName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName) && fileName.Length <= 100 && Path.GetFileName(fileName) == fileName
        && !fileName.StartsWith('.') && fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private string TempPath(string purpose) =>
        Path.Combine(Root, string.Create(CultureInfo.InvariantCulture, $"{AvatarFileNames.TempPrefix}{purpose}-{Guid.NewGuid():N}"));

    private static TimeSpan Remaining(DateTimeOffset deadline)
    {
        var left = deadline - DateTimeOffset.UtcNow;
        return left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1);
    }

    /// <summary>Copies at most one byte more than the limit, so an oversized upload is never read to its end.</summary>
    private static async Task<(long Length, byte[] Head)> CopyLimitedAsync(Stream source, string path, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using var file = new FileStream(path, options);
        var buffer = new byte[81920];
        var head = new byte[AvatarRules.SniffLength];
        var headLength = 0;
        long total = 0;
        while (total <= AvatarRules.MaxBytes)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, AvatarRules.MaxBytes + 1 - total)), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
                break;
            if (headLength < head.Length)
            {
                var take = Math.Min(read, head.Length - headLength);
                buffer.AsSpan(0, take).CopyTo(head.AsSpan(headLength));
                headLength += take;
            }
            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            total += read;
        }
        return (total, head[..headLength]);
    }

    private static async Task<string> Sha8Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash)[..8];
    }

    private static async Task<AvatarCodecs> ProbeCodecsAsync()
    {
        if (FfmpegTools.Ffmpeg is not { } ffmpeg)
            return new AvatarCodecs(false, false);
        var encoders = await FfmpegTools.RunAsync(ffmpeg, ["-hide_banner", "-encoders"], ProcessingTimeout, CancellationToken.None).ConfigureAwait(false);
        return AvatarCodecs.Parse(encoders.Output);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Avatar upload refused: FFmpeg or ffprobe is not installed.")]
    private static partial void LogFfmpegMissing(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Avatar upload unreadable: {Tool} exited with {ExitCode}: {Errors}")]
    private static partial void LogUnreadable(ILogger logger, string tool, int exitCode, string errors);
}

/// <summary>
/// Avatar URLs: <c>api/v1/users/{id}/avatar?v=&lt;sha8&gt;&amp;st=&lt;token&gt;</c> (relative to <c>Http:BaseUrl</c>). The
/// token is an image token over the owner and the file name with the image window (D17); it carries the owner, not a
/// viewer, because every API that shows a user builds the same URL without knowing who asks.
/// </summary>
public sealed class UserAvatarUrls(IMediaUrlSigner signer) : IUserAvatarUrls
{
    /// <summary>Fixed generation in the token: a password change of the owner must not break the avatar for everyone.</summary>
    internal const long Generation = 0;

    public string? For(Guid userId, string? avatarFile)
    {
        if (AvatarFileNames.Version(avatarFile) is not { } version)
            return null;
        var token = signer.SignProviderImage(userId, Generation, Reference(userId, avatarFile!));
        return string.Create(CultureInfo.InvariantCulture, $"api/v1/users/{userId}/avatar?v={version}&st={Uri.EscapeDataString(token)}");
    }

    /// <summary>Whether <paramref name="token"/> was issued by <see cref="For"/> for this owner and file and is not expired.</summary>
    public bool Verify(string? token, Guid userId, string avatarFile) =>
        signer.ReadImageToken(token) is { } info && info.UserId == userId
        && signer.VerifyProviderImage(token, Reference(userId, avatarFile), Generation) == MediaTokenStatus.Valid;

    private static string Reference(Guid userId, string avatarFile) =>
        string.Create(CultureInfo.InvariantCulture, $"user-avatar:{userId:N}:{avatarFile}");
}

using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;

namespace Snugshelf.Metadata.Anime;

/// <summary>
/// Job <c>anime-mapping</c> (D155 (j)): downloads the Fribb/anime-lists file (GitHub raw, at most <see cref="MaxBytes"/>)
/// into <see cref="AnimeMappingStore"/>. A failed or broken download fails the job and keeps the last good file.
/// </summary>
public sealed partial class AnimeMappingJob(IHttpClientFactory http, AnimeMappingStore store, ILogger<AnimeMappingJob> logger) : IJobHandler
{
    public const string HttpClientName = "anime-mapping";

    public static readonly Uri SourceUrl = new("https://raw.githubusercontent.com/Fribb/anime-lists/master/anime-list-full.json");

    public const long MaxBytes = 64L * 1024 * 1024;

    public string Kind => JobKinds.AnimeMapping;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var count = await DownloadAsync(cancellationToken).ConfigureAwait(false);
        context.SetResult(new Dictionary<string, long>(StringComparer.Ordinal) { ["mappings"] = count });
    }

    /// <summary>One download; returns the number of TMDB mappings of the stored file.</summary>
    public async Task<int> DownloadAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, SourceUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new JobFailedException(ErrorCode, $"The anime mapping download answered {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength > MaxBytes)
                throw new JobFailedException(ErrorCode, "The anime mapping is larger than allowed.");
            var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                var count = await store.ReplaceAsync(new LimitedStream(body, MaxBytes), cancellationToken).ConfigureAwait(false);
                LogStored(logger, count);
                return count;
            }
        }
        catch (Exception e) when (e is HttpRequestException or InvalidDataException || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new JobFailedException(ErrorCode, "The anime mapping could not be downloaded: " + e.Message);
        }
    }

    /// <summary>Code of a failed download: the provider code the WebUI already names.</summary>
    public const string ErrorCode = Refresh.MetadataRefreshJobHandler.ProviderUnavailableNotice;

    [LoggerMessage(Level = LogLevel.Information, Message = "Stored the anime mapping with {Count} TMDB ids")]
    private static partial void LogStored(ILogger logger, int count);

    /// <summary>Fails a read beyond <c>limit</c> bytes, so a server without a length header cannot fill the disk.</summary>
    private sealed class LimitedStream(Stream inner, long limit) : Stream
    {
        private long _read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Count(int read)
        {
            _read += read;
            if (_read > limit)
                throw new InvalidDataException("The anime mapping is larger than allowed.");
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>
/// Daily trigger of <c>anime-mapping</c> (D155 (j)): every <see cref="Tick"/> it enqueues the job when a library has the
/// anime switch on, the stored mapping is missing or older than <see cref="MaxAge"/> and no such job waits or runs.
/// The first check comes one tick after the start, so test hosts never download.
/// </summary>
public sealed partial class AnimeMappingScheduler(IServiceProvider services, TimeProvider time, ILogger<AnimeMappingScheduler> logger) : BackgroundService
{
    internal static readonly TimeSpan Tick = TimeSpan.FromHours(1);

    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(Tick, time, stoppingToken).ConfigureAwait(false);
                await EnqueueIfDueAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary><c>true</c> when a job was enqueued.</summary>
    internal async Task<bool> EnqueueIfDueAsync(CancellationToken cancellationToken)
    {
        try
        {
            var scheduler = services.GetRequiredService<IJobScheduler>();
            if (!scheduler.CanRun(JobKinds.AnimeMapping))
                return false;
            var file = new FileInfo(services.GetRequiredService<AnimeMappingStore>().FilePath);
            if (file.Exists && time.GetUtcNow() - new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero) < MaxAge)
                return false;
            await using (var db = await services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                var settings = await db.Libraries.AsNoTracking().Where(l => l.DeletingAt == null).Select(l => l.Settings)
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                if (!settings.Any(AnimeLibrarySetting.IsOn))
                    return false;
                if (await db.Jobs.AnyAsync(j => j.Kind == JobKinds.AnimeMapping && (j.State == Core.Entities.JobState.Queued || j.State == Core.Entities.JobState.Running), cancellationToken)
                        .ConfigureAwait(false))
                    return false;
            }
            await scheduler.EnqueueAsync(new JobRequest(JobKinds.AnimeMapping), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogEnqueueFailed(logger, e);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not enqueue the anime mapping refresh")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception);
}

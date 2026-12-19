using System.IO.Pipelines;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Monitoring;

/// <summary>Gesendete Bytes aller Antworten seit dem Start, getrennt nach lokalen und entfernten Clients.</summary>
public sealed class TrafficCounter
{
    private long _local;
    private long _remote;

    public long SentLocal => Interlocked.Read(ref _local);

    public long SentRemote => Interlocked.Read(ref _remote);

    public void Add(bool local, long bytes)
    {
        if (bytes <= 0)
            return;
        if (local)
            Interlocked.Add(ref _local, bytes);
        else
            Interlocked.Add(ref _remote, bytes);
    }
}

public static class TrafficCounting
{
    /// <summary>
    /// Zählt den Antwort-Body jedes Requests. Steht direkt hinter den Forwarded-Headern, damit lokal/entfernt nach der
    /// echten Client-Adresse geht (<see cref="NetworkPolicy.IsLocal"/>, wie <c>IsRemote</c> der Sessions).
    /// </summary>
    public static IApplicationBuilder UseSnugshelfTrafficCounting(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var counter = app.ApplicationServices.GetRequiredService<TrafficCounter>();
        var network = app.ApplicationServices.GetRequiredService<NetworkPolicy>();
        return app.Use((HttpContext context, RequestDelegate next) =>
        {
            if (context.Features.Get<IHttpResponseBodyFeature>() is { } inner)
            {
                var local = network.IsLocal(context.Connection.RemoteIpAddress);
                context.Features.Set<IHttpResponseBodyFeature>(new CountingResponseBody(inner, bytes => counter.Add(local, bytes)));
            }
            return next(context);
        });
    }
}

/// <summary>
/// Reicht alles an den Body des Servers weiter und meldet die geschriebenen Bytes. Wer über <see cref="Stream"/> schreibt,
/// landet im <see cref="Stream"/> des Servers, nicht in <see cref="Writer"/>, und wird so genau einmal gezählt. Ebenso
/// <see cref="SendFileAsync"/>.
/// </summary>
public sealed class CountingResponseBody(IHttpResponseBodyFeature inner, Action<long> sent) : IHttpResponseBodyFeature
{
    private CountingStream? _stream;
    private CountingPipeWriter? _writer;

    public Stream Stream => _stream ??= new CountingStream(inner.Stream, sent);

    public PipeWriter Writer => _writer ??= new CountingPipeWriter(inner.Writer, sent);

    public void DisableBuffering() => inner.DisableBuffering();

    public Task StartAsync(CancellationToken cancellationToken = default) => inner.StartAsync(cancellationToken);

    public Task CompleteAsync() => inner.CompleteAsync();

    public async Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default)
    {
        await inner.SendFileAsync(path, offset, count, cancellationToken).ConfigureAwait(false);
        sent(count ?? Math.Max(0, new FileInfo(path).Length - offset));
    }
}

internal sealed class CountingPipeWriter(PipeWriter inner, Action<long> sent) : PipeWriter
{
    public override bool CanGetUnflushedBytes => inner.CanGetUnflushedBytes;

    public override long UnflushedBytes => inner.UnflushedBytes;

    public override void Advance(int bytes)
    {
        inner.Advance(bytes);
        sent(bytes);
    }

    public override void CancelPendingFlush() => inner.CancelPendingFlush();

    public override void Complete(Exception? exception = null) => inner.Complete(exception);

    public override ValueTask CompleteAsync(Exception? exception = null) => inner.CompleteAsync(exception);

    public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default) => inner.FlushAsync(cancellationToken);

    public override Memory<byte> GetMemory(int sizeHint = 0) => inner.GetMemory(sizeHint);

    public override Span<byte> GetSpan(int sizeHint = 0) => inner.GetSpan(sizeHint);
}

internal sealed class CountingStream(Stream inner, Action<long> sent) : Stream
{
    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => inner.CanWrite;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() => inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
    {
        inner.Write(buffer, offset, count);
        sent(count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        inner.Write(buffer);
        sent(buffer.Length);
    }

    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        await inner.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        sent(count);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        sent(buffer.Length);
    }

    public override void WriteByte(byte value)
    {
        inner.WriteByte(value);
        sent(1);
    }
}

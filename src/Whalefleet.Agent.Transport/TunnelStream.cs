using System.Threading.Channels;

namespace Whalefleet.Agent.Transport;

/// <summary>
/// 隧道里的一条字节流：以 <see cref="Stream"/> 的形态对外，读写都经由帧传输。
/// </summary>
public sealed class TunnelStream : Stream
{
    private readonly DockerTunnel _tunnel;
    private readonly Channel<byte[]> _incoming = Channel.CreateBounded<byte[]>(DockerTunnel.WindowSize);
    private readonly SemaphoreSlim _credit = new(DockerTunnel.WindowSize, DockerTunnel.WindowSize);
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly CancellationTokenSource _closed = new();
    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private byte[]? _current;
    private int _offset;
    private int _receiveSequence;
    private int _sendSequence;
    private bool _remoteEnded;
    private bool _localEnded;
    private int _disposed;

    internal TunnelStream(DockerTunnel tunnel, int id)
    {
        _tunnel = tunnel;
        this.Id = id;
    }

    internal int Id { get; }

    internal CancellationToken Closed => _closed.Token;

    /// <inheritdoc />
    public override bool CanRead => !_closed.IsCancellationRequested;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => !_closed.IsCancellationRequested && !_localEnded;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    internal Task WaitForOpenAsync(CancellationToken cancellationToken) =>
        _opened.Task.WaitAsync(cancellationToken);

    internal Task SendAsync(TunnelFrameKind kind, CancellationToken cancellationToken) =>
        _tunnel.SendAsync(new(_tunnel.SessionId, this.Id, kind), cancellationToken);

    internal bool Receive(TunnelFrame frame)
    {
        if (_closed.IsCancellationRequested)
        {
            return true;
        }

        if (frame.Kind != TunnelFrameKind.Data && frame.Data is not null)
        {
            return false;
        }

        switch (frame.Kind)
        {
            case TunnelFrameKind.Opened:
                return _opened.TrySetResult();
            case TunnelFrameKind.Data when !_remoteEnded && frame.Sequence == _receiveSequence
                && frame.Data is { Length: > 0 and <= DockerTunnel.ChunkSize } data:
                _receiveSequence++;
                return _incoming.Writer.TryWrite(data);
            case TunnelFrameKind.End when !_remoteEnded && frame.Sequence == _receiveSequence:
                _remoteEnded = true;
                _incoming.Writer.TryComplete();
                return true;
            case TunnelFrameKind.Credit:
                try
                {
                    _credit.Release();
                    return true;
                }
                catch (SemaphoreFullException)
                {
                    return false;
                }
            case TunnelFrameKind.Reset:
                this.Abort();
                return true;
            default:
                return false;
        }
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
        if (_current is null)
        {
            if (!await _incoming.Reader.WaitToReadAsync(linked.Token).ConfigureAwait(false))
            {
                return 0;
            }

            _current = await _incoming.Reader.ReadAsync(linked.Token).ConfigureAwait(false);
            _offset = 0;
        }

        var count = Math.Min(buffer.Length, _current.Length - _offset);
        _current.AsMemory(_offset, count).CopyTo(buffer);
        _offset += count;
        if (_offset == _current.Length)
        {
            _current = null;
            await this.SendAsync(TunnelFrameKind.Credit, linked.Token).ConfigureAwait(false);
        }

        return count;
    }

    /// <inheritdoc />
    public override async ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
        await _writer.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (_localEnded)
            {
                throw new IOException("Agent 流的写方向已关闭");
            }

            while (!buffer.IsEmpty)
            {
                var count = Math.Min(buffer.Length, DockerTunnel.ChunkSize);
                await _credit.WaitAsync(linked.Token).ConfigureAwait(false);
                await _tunnel.SendAsync(
                    new(_tunnel.SessionId, this.Id, TunnelFrameKind.Data, _sendSequence++, buffer[..count].ToArray()),
                    linked.Token).ConfigureAwait(false);
                buffer = buffer[count..];
            }
        }
        finally
        {
            _writer.Release();
        }
    }

    /// <summary>
    /// 关闭写方向：向对端发出结束帧，之后不可再写。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task CloseWriteAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
        await _writer.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (!_localEnded)
            {
                _localEnded = true;
                await _tunnel.SendAsync(
                    new(_tunnel.SessionId, this.Id, TunnelFrameKind.End, _sendSequence),
                    linked.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            _writer.Release();
        }
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) =>
        this.ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        this.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) =>
        this.WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        this.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override void Flush() { }

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    internal void Abort()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            this.Release();
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _ = this.CloseAsync();
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await this.CloseAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private async Task CloseAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        this.Release();
        if (_localEnded && _remoteEnded)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await this.SendAsync(TunnelFrameKind.Reset, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException)
        {
            // 远端连接断开时会自行释放对应流。
        }
    }

    private void Release()
    {
        _tunnel.Release(this);
        _opened.TrySetCanceled();
        _closed.Cancel();
        _incoming.Writer.TryComplete();
    }
}

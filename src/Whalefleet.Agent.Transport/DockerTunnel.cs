using System.Collections.Concurrent;
using System.Net.Sockets;

namespace Whalefleet.Agent.Transport;

/// <summary>
/// 一条管理会话内的 Docker 字节流。只有平台侧可以发起打开。
/// </summary>
public sealed class DockerTunnel(
    Guid sessionId,
    Func<TunnelFrame, CancellationToken, Task> send,
    string? localSocketPath = null) : IDisposable
{
    /// <summary>
    /// 隧道协议版本号。
    /// </summary>
    public const int ProtocolVersion = 1;

    /// <summary>
    /// 单个数据帧的最大字节数。
    /// </summary>
    public const int ChunkSize = 16 * 1024;

    /// <summary>
    /// 流量控制窗口大小：未确认的帧数上限。
    /// </summary>
    public const int WindowSize = 4;

    /// <summary>
    /// 单个会话允许并存的最大流数量。
    /// </summary>
    public const int StreamLimit = 64;

    private readonly ConcurrentDictionary<int, TunnelStream> _streams = new();
    private readonly CancellationTokenSource _closed = new();
    private int _nextStream;
    private int _streamCount;
    private int _disposed;

    /// <summary>
    /// 会话标识：帧按它归属到具体会话。
    /// </summary>
    public Guid SessionId { get; } = sessionId;

    /// <summary>
    /// 打开一条新的 Docker 字节流。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已建立的流；需等待远端确认后才可读写。</returns>
    public async Task<TunnelStream> OpenAsync(CancellationToken cancellationToken)
    {
        if (localSocketPath is not null)
        {
            throw new InvalidOperationException("只有平台可以打开 Docker 流");
        }

        var stream = this.Add(Interlocked.Increment(ref _nextStream))
            ?? throw new IOException("Agent Docker 活跃流已达上限或会话已关闭");
        try
        {
            await stream.SendAsync(TunnelFrameKind.Open, cancellationToken).ConfigureAwait(false);
            await stream.WaitForOpenAsync(cancellationToken).ConfigureAwait(false);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// 处理收到的一帧：按流号分发，必要时结束整个会话。
    /// </summary>
    /// <param name="frame">收到的帧。</param>
    public void Receive(TunnelFrame frame)
    {
        if (frame.SessionId != this.SessionId || frame.StreamId <= 0 || _closed.IsCancellationRequested)
        {
            return;
        }

        if (frame.Kind == TunnelFrameKind.Open)
        {
            if (localSocketPath is null || frame.Data is not null || frame.Sequence != 0)
            {
                this.Dispose();
                return;
            }

            if (_streams.ContainsKey(frame.StreamId))
            {
                this.Dispose();
                return;
            }

            _ = this.AcceptAsync(frame.StreamId, localSocketPath);
            return;
        }

        if (_streams.TryGetValue(frame.StreamId, out var stream) && !stream.Receive(frame))
        {
            this.Dispose();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _closed.Cancel();
        foreach (var stream in _streams.Values)
        {
            stream.Abort();
        }

        // 正在开始的调用仍可能读取 token。CTS 随会话对象一起回收。
    }

    internal async Task SendAsync(TunnelFrame frame, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
        try
        {
            await send(frame, linked.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            this.Dispose();
            throw new IOException("Agent 会话发送失败", exception);
        }
    }

    internal void Release(TunnelStream stream)
    {
        if (_streams.TryRemove(new KeyValuePair<int, TunnelStream>(stream.Id, stream)))
        {
            Interlocked.Decrement(ref _streamCount);
        }
    }

    private TunnelStream? Add(int id)
    {
        if (_closed.IsCancellationRequested || id <= 0)
        {
            return null;
        }

        if (Interlocked.Increment(ref _streamCount) > StreamLimit)
        {
            Interlocked.Decrement(ref _streamCount);
            return null;
        }

        var stream = new TunnelStream(this, id);
        if (!_streams.TryAdd(id, stream))
        {
            Interlocked.Decrement(ref _streamCount);
            return null;
        }

        if (_closed.IsCancellationRequested)
        {
            stream.Abort();
            return null;
        }

        return stream;
    }

    private async Task AcceptAsync(int id, string path)
    {
        var stream = this.Add(id);
        if (stream is null)
        {
            try
            {
                await this.SendAsync(
                    new(this.SessionId, id, TunnelFrameKind.Reset),
                    _closed.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException)
            {
                // 会话已结束，发起端也会收到断开信号。
            }

            return;
        }

        await using (stream.ConfigureAwait(false))
        using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            using var finished = new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stream.Closed, finished.Token);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), linked.Token).ConfigureAwait(false);
                await using var docker = new NetworkStream(socket);
                await stream.SendAsync(TunnelFrameKind.Opened, linked.Token).ConfigureAwait(false);
                var upload = CopyToDockerAsync(stream, docker, socket, linked.Token);
                var download = CopyFromDockerAsync(docker, stream, linked.Token);
                var first = await Task.WhenAny(upload, download).ConfigureAwait(false);
                if (!first.IsCompletedSuccessfully)
                {
                    await finished.CancelAsync().ConfigureAwait(false);
                }

                await Task.WhenAll(upload, download).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException
                or ObjectDisposedException)
            {
                // DisposeAsync 会通知远端释放该流。
            }
        }
    }

    private static async Task CopyToDockerAsync(
        TunnelStream source, Stream destination, Socket socket, CancellationToken cancellationToken)
    {
        await source.CopyToAsync(destination, ChunkSize, cancellationToken).ConfigureAwait(false);
        socket.Shutdown(SocketShutdown.Send);
    }

    private static async Task CopyFromDockerAsync(
        Stream source, TunnelStream destination, CancellationToken cancellationToken)
    {
        await source.CopyToAsync(destination, ChunkSize, cancellationToken).ConfigureAwait(false);
        await destination.CloseWriteAsync(cancellationToken).ConfigureAwait(false);
    }
}

using Docker.DotNet;
using Docker.DotNet.Handler.Abstractions;

using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Client;

using Whalefleet.Agent.Transport;
using Whalefleet.Application.Common;
using Whalefleet.Application.Containers;

namespace Whalefleet.Infrastructure.Docker;

/// <summary>
/// 把 Docker SDK 的 HTTP 与升级连接复用到管理会话。
/// </summary>
internal sealed class AgentDockerTransport : IDockerHandlerFactory<DockerTunnel>
{
    private static readonly AgentDockerTransport _factory = new();

    public static IDockerClient CreateClient(DockerTunnel tunnel, ILogger logger) =>
        new DockerClientBuilder()
            .WithLogger(logger)
            .WithAuthProvider(new RawContainerInspect(NoopAuthProvider.Instance))
            .WithEndpoint(new Uri("http://docker.agent"))
            .WithTransportOptions(_factory, tunnel)
            .Build();

    public ResolvedTransport CreateHandler(ResolvedClientOptions clientOptions, ILogger logger) =>
        throw new InvalidOperationException("必须为 Docker Agent 传入已建立的会话");

    public ResolvedTransport CreateHandler(
        DockerTunnel transportOptions, ResolvedClientOptions clientOptions, ILogger logger)
    {
        var handler = new ManagedHandler(
            new ManagedHandler.StreamOpener(async (_, _, cancellationToken) =>
                new DockerConnectionStream(await OpenAsync(transportOptions, cancellationToken).ConfigureAwait(false))),
            logger)
        {
            UseProxy = false,
            RedirectMode = RedirectMode.None,
        };
        return new ResolvedTransport(new AgentRequestHandler(handler), clientOptions.Endpoint);
    }

    public Task<WriteClosableStream> HijackStreamAsync(HttpContent content) =>
        content is HttpConnectionResponseContent response
            ? Task.FromResult(response.HijackStream())
            : throw new NotSupportedException("Docker 响应未提供可升级的连接");

    private static async Task<TunnelStream> OpenAsync(DockerTunnel tunnel, CancellationToken cancellationToken)
    {
        try
        {
            return await tunnel.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is IOException or OperationCanceledException)
        {
            throw new BusinessException(ErrorCodes.HostUnreachable, "无法通过 Agent 连接 Docker 守护进程", exception);
        }
    }

    private sealed class AgentRequestHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested
                && exception is HttpRequestException or IOException or OperationCanceledException)
            {
                var message = request.Method == HttpMethod.Get || request.Method == HttpMethod.Head
                    ? "Agent 与 Docker 的连接已中断"
                    : "Agent 与 Docker 的连接已中断，操作结果待确认，请先核对资源状态";
                throw new BusinessException(ErrorCodes.HostUnreachable, message, exception);
            }
        }
    }

    private sealed class DockerConnectionStream(TunnelStream stream) : WriteClosableStream
    {
        public override bool CanRead => stream.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => stream.CanWrite;
        public override bool CanCloseWrite => stream.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            stream.ReadAsync(buffer, offset, count, cancellationToken);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            stream.ReadAsync(buffer, cancellationToken);

        public override void Write(byte[] buffer, int offset, int count) => stream.Write(buffer, offset, count);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            stream.WriteAsync(buffer, offset, count, cancellationToken);
        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            stream.WriteAsync(buffer, cancellationToken);

        public override void CloseWrite() => stream.CloseWriteAsync().GetAwaiter().GetResult();
        public override void Flush() => stream.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                stream.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

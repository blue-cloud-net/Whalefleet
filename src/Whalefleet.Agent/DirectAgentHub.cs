using Microsoft.AspNetCore.SignalR;

using Whalefleet.Agent.Transport;

namespace Whalefleet.Agent;

internal sealed class DirectAgentHub(
    AgentInstallation installation, DirectSession session, HostMetricsCollector collector) : Hub
{
    public AgentIdentity Register(AgentHandshake handshake)
    {
        if (handshake.ProtocolVersion != DockerTunnel.ProtocolVersion || handshake.SessionId == Guid.Empty)
        {
            throw new HubException("Agent 协议版本不匹配");
        }

        session.Register(this.Context.ConnectionId, handshake.SessionId, this.Clients.Caller, this.Context.Abort);
        return installation.Identity;
    }

    public AgentIdentity Heartbeat() => installation.Identity;

    /// <summary>
    /// 返回一次宿主机指标采样（供平台主动拉取）。
    /// </summary>
    /// <returns>本次采样。</returns>
    /// <remarks>
    /// <b>采集失败要抛出去</b>：平台侧对这个方法的调用自带容错，
    /// 抛异常只会被它记一条调试日志，不会把连接拆掉。
    /// </remarks>
    public HostMetricsSample GetHostMetrics() => collector.Collect();

    public void Frame(TunnelFrame frame) => session.Receive(this.Context.ConnectionId, frame);

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        session.Disconnect(this.Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

internal sealed class DirectSession(string socketPath)
{
    private readonly Lock _gate = new();
    private Connection? _connection;

    public void Register(string connectionId, Guid sessionId, IClientProxy caller, Action abort)
    {
        lock (_gate)
        {
            if (_connection?.Id == connectionId)
            {
                throw new HubException("当前连接已经注册");
            }

            var previous = _connection;
            _connection = new Connection(connectionId, new DockerTunnel(sessionId,
                (frame, token) => caller.SendAsync(AgentProtocol.FrameMethod, frame, token), socketPath), abort);
            previous?.Tunnel.Dispose();
            previous?.Abort();
        }
    }

    public void Receive(string connectionId, TunnelFrame frame)
    {
        lock (_gate)
        {
            if (_connection?.Id == connectionId)
            {
                _connection.Tunnel.Receive(frame);
            }
        }
    }

    public void Disconnect(string? connectionId = null)
    {
        lock (_gate)
        {
            if (_connection is { } connection && (connectionId is null || connection.Id == connectionId))
            {
                _connection = null;
                connection.Tunnel.Dispose();
                if (connectionId is null)
                {
                    connection.Abort();
                }
            }
        }
    }

    private sealed record Connection(string Id, DockerTunnel Tunnel, Action Abort);
}

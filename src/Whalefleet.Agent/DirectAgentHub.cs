using Microsoft.AspNetCore.SignalR;

using Whalefleet.Agent.Transport;

namespace Whalefleet.Agent;

internal sealed class DirectAgentHub(AgentInstallation installation, DirectSession session) : Hub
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

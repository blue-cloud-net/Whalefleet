using Docker.DotNet;

using Whalefleet.Core.Hosts;

namespace Whalefleet.Application.Abstractions.Agents;

public sealed record AgentHostStatus(
    string? Mode, string State, string? Version, DateTimeOffset? LastSeenAt, bool? DockerReachable);

/// <summary>平台上的 Agent 会话访问方式。</summary>
public interface IAgentHostAccess
{
    AgentHostStatus GetStatus(DockerHost host);

    IDisposable Retain(Guid hostId);

    void Invalidate(Guid hostId);

    Task RecordEngineAsync(DockerHost host, string engineId, CancellationToken cancellationToken);

    Task<IDockerClient> GetClientAsync(DockerHost host, CancellationToken cancellationToken);
}

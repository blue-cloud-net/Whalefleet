using Docker.DotNet;

using Whalefleet.Core.Hosts;

namespace Whalefleet.Application.Abstractions.Agents;

/// <summary>
/// 主机的 Agent 连接状态快照。
/// </summary>
/// <param name="Mode">连接模式（direct / edge）。</param>
/// <param name="State">状态档位（connected / standby / offline 等）。</param>
/// <param name="Version">Agent 版本；未知时为 <see langword="null"/>。</param>
/// <param name="LastSeenAt">最近一次收到心跳的时刻；未知时为 <see langword="null"/>。</param>
/// <param name="DockerReachable">Docker 是否可达；未知时为 <see langword="null"/>。</param>
public sealed record AgentHostStatus(
    string? Mode, string State, string? Version, DateTimeOffset? LastSeenAt, bool? DockerReachable);

/// <summary>
/// 平台上的 Agent 会话访问方式。
/// </summary>
public interface IAgentHostAccess
{
    /// <summary>
    /// 读取主机的 Agent 连接状态。
    /// </summary>
    /// <param name="host">主机。</param>
    /// <returns>状态快照。</returns>
    AgentHostStatus GetStatus(DockerHost host);

    /// <summary>
    /// 占用主机的 Agent 会话，使其在租约释放前不被回收。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <returns>释放租约时释放。</returns>
    IDisposable Retain(Guid hostId);

    /// <summary>
    /// 作废主机的 Agent 会话与连接。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    void Invalidate(Guid hostId);

    /// <summary>
    /// 记录 Agent 侧观察到的 Docker Engine 标识。
    /// </summary>
    /// <param name="host">主机。</param>
    /// <param name="engineId">Engine 标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task RecordEngineAsync(DockerHost host, string engineId, CancellationToken cancellationToken);

    /// <summary>
    /// 取得主机的 Docker 客户端。
    /// </summary>
    /// <param name="host">主机。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>Docker 客户端；主机不可达时抛出业务异常。</returns>
    Task<IDockerClient> GetClientAsync(DockerHost host, CancellationToken cancellationToken);
}

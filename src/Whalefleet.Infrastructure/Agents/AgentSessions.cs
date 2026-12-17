using System.Collections.Concurrent;

using Docker.DotNet;
using Microsoft.Extensions.Logging;

using Whalefleet.Agent.Transport;
using Whalefleet.Application.Abstractions.Agents;
using Whalefleet.Application.Common;
using Whalefleet.Core.Hosts;
using Whalefleet.Infrastructure.Docker;

namespace Whalefleet.Infrastructure.Agents;

/// <summary>
/// Agent 主机会话的进程内状态：谁连着、连的是哪个隧道、租约还有没有人在用。
/// </summary>
public sealed class AgentSessions(TimeProvider time, ILogger<AgentSessions> logger, AgentConnectionStore store)
    : IAgentHostAccess, IDisposable
{
    private static readonly TimeSpan _wakeTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan _idleTimeout = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    /// <summary>
    /// 读取主机的 Agent 连接状态。
    /// </summary>
    /// <param name="host">主机。</param>
    /// <returns>状态快照。</returns>
    public AgentHostStatus GetStatus(DockerHost host)
    {
        if (!_entries.TryGetValue(host.Id, out var entry))
        {
            return new(null, host.Enabled ? "offline" : "disabled", null, null, null);
        }

        lock (entry)
        {
            var state = entry.Binding.RevokePending != 0 ? "revocationPending"
                : !host.Enabled ? "disabled"
                : entry.Binding.Mode == "direct" && entry.Binding.ProtectedCredential is null ? "unpaired"
                : entry.Session is not null ? "connected"
                : entry.Error ? "connectionError"
                : entry.Dialing || entry.Pending is not null ? "connecting"
                : entry.Binding.Mode == "edge" && entry.Binding.InstallationId is null ? "unpaired"
                : entry.Binding.Mode == "edge" && entry.LastSeen is { } lastSeen
                  && time.GetUtcNow() - lastSeen < TimeSpan.FromSeconds(15) ? "standby"
                : "offline";

            return new(entry.Binding.Mode, state, entry.Version, entry.LastSeen, entry.Reachable);
        }
    }

    /// <summary>
    /// 取得主机的 Docker 客户端。
    /// </summary>
    /// <param name="host">主机。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>Docker 客户端；主机不可达时抛出业务异常。</returns>
    public async Task<IDockerClient> GetClientAsync(DockerHost host, CancellationToken cancellationToken)
    {
        var session = await this.WaitAsync(host.Id, !AgentAccessContext.ConnectedOnly, cancellationToken)
            .ConfigureAwait(false);
        return session.Client;
    }

    /// <summary>
    /// 记住 Agent 侧观察到的 Docker Engine 标识，便于之后核对「是否同一个 Engine」。
    /// </summary>
    /// <param name="host">主机。</param>
    /// <param name="engineId">Engine 标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public Task RecordEngineAsync(DockerHost host, string engineId, CancellationToken cancellationToken) =>
        host.Type != DockerHostType.Agent && !String.IsNullOrWhiteSpace(engineId)
            ? store.RememberEngineAsync(host.Id, AgentEngineIdentity.Fingerprint(host), engineId, cancellationToken)
            : Task.CompletedTask;

    /// <summary>
    /// 为某个 Agent 主机占用一份租约；租约在期间不会被空闲回收。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <returns>租约对象，释放时归还占用。</returns>
    public IDisposable Retain(Guid hostId)
    {
        if (AgentAccessContext.ConnectedOnly || !_entries.TryGetValue(hostId, out var entry))
        {
            return EmptyLease.Instance;
        }

        lock (entry)
        {
            entry.Leases++;
        }

        return new Lease(entry, time);
    }

    /// <summary>
    /// 用最新的绑定快照刷新会话状态；版本倒退或绑定失效时作废旧会话。
    /// </summary>
    /// <param name="binding">绑定快照。</param>
    public void Observe(AgentBinding binding)
    {
        var entry = _entries.GetOrAdd(binding.Id, _ => new Entry(binding));
        lock (entry)
        {
            if (binding.Revision < entry.Binding.Revision)
            {
                return;
            }

            if (binding.Revision != entry.Binding.Revision || binding.Enabled == 0 || binding.RevokePending != 0)
            {
                Invalidate(entry);
            }

            entry.Binding = binding;
        }
    }

    /// <summary>
    /// 处理 Agent 的签到：刷新最后可见时间，并回应可能存在的唤醒请求。
    /// </summary>
    /// <param name="binding">绑定快照。</param>
    /// <param name="identity">Agent 上报的身份信息。</param>
    /// <returns>唤醒应答；没有待处理的唤醒时返回空值。</returns>
    public AgentWake CheckIn(AgentBinding binding, AgentIdentity identity)
    {
        this.Observe(binding);
        var entry = _entries[binding.Id];
        lock (entry)
        {
            if (entry.Binding.Revision != binding.Revision || entry.Binding.Enabled == 0)
            {
                return new(null, null);
            }

            entry.LastSeen = time.GetUtcNow();
            entry.Version = identity.Version;
            entry.Error = identity.ProtocolVersion != DockerTunnel.ProtocolVersion;
            return entry.Pending is { } pending && !entry.Error
                ? new AgentWake(pending.Ticket, pending.SessionId)
                : new AgentWake(null, null);
        }
    }

    /// <summary>
    /// 登记一条已建立的 Agent 连接；只有匹配待处理唤醒票据时才接受。
    /// </summary>
    /// <param name="binding">绑定快照。</param>
    /// <param name="ticket">唤醒票据。</param>
    /// <param name="sessionId">会话标识。</param>
    /// <param name="connectionId">连接标识。</param>
    /// <param name="identity">Agent 上报的身份信息。</param>
    /// <param name="send">向 Agent 发送帧的回调。</param>
    /// <param name="disconnect">断开连接的回调。</param>
    /// <returns>登记成功返回 <see langword="true"/>。</returns>
    public bool Register(
        AgentBinding binding, Guid? ticket, Guid sessionId, string connectionId, AgentIdentity? identity,
        Func<TunnelFrame, CancellationToken, Task> send, Action disconnect)
    {
        this.Observe(binding);
        var entry = _entries[binding.Id];
        lock (entry)
        {
            if (entry.Binding.Revision != binding.Revision || entry.Binding.Enabled == 0 || entry.Session is not null
                || (binding.Mode == "edge" && (entry.Pending is not { } pending
                    || pending.Expires <= time.GetUtcNow()
                    || pending.Ticket != ticket
                    || pending.SessionId != sessionId)))
            {
                return false;
            }

            var tunnel = new DockerTunnel(sessionId, send);
            var session = new Session(
                connectionId,
                tunnel,
                AgentDockerTransport.CreateClient(tunnel, logger),
                disconnect);
            entry.Session = session;
            entry.LastSeen = time.GetUtcNow();
            entry.LastActivity = entry.LastSeen.Value;
            entry.Reachable = null;
            entry.Dialing = false;
            entry.Error = false;
            if (identity is not null)
            {
                entry.Version = identity.Version;
            }

            entry.Pending?.Ready.TrySetResult(session);
            entry.Pending = null;
            return true;
        }
    }

    /// <summary>
    /// 把 Agent 发来的帧投递给对应会话的隧道。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="connectionId">连接标识。</param>
    /// <param name="frame">隧道帧。</param>
    public void Receive(Guid hostId, string connectionId, TunnelFrame frame)
    {
        if (_entries.TryGetValue(hostId, out var entry))
        {
            lock (entry)
            {
                if (entry.Session is { } session && session.Id == connectionId)
                {
                    session.Tunnel.Receive(frame);
                }
            }
        }
    }

    /// <summary>
    /// 刷新连接的最后可见时间。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="connectionId">连接标识。</param>
    public void Heartbeat(Guid hostId, string connectionId)
    {
        if (_entries.TryGetValue(hostId, out var entry))
        {
            lock (entry)
            {
                if (entry.Session?.Id == connectionId)
                {
                    entry.LastSeen = time.GetUtcNow();
                }
            }
        }
    }

    /// <summary>
    /// 处理连接断开：作废该主机上的会话。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="connectionId">连接标识。</param>
    public void Disconnected(Guid hostId, string connectionId)
    {
        if (_entries.TryGetValue(hostId, out var entry))
        {
            lock (entry)
            {
                if (entry.Session?.Id == connectionId)
                {
                    Invalidate(entry);
                }
            }
        }
    }

    /// <summary>
    /// 更新主机的拨号中／出错标记。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="dialing">是否正在拨号。</param>
    /// <param name="error">是否处于错误状态。</param>
    public void SetDialState(Guid hostId, bool dialing, bool error)
    {
        if (_entries.TryGetValue(hostId, out var entry))
        {
            lock (entry)
            {
                entry.Dialing = dialing;
                entry.Error = error;
            }
        }
    }

    /// <summary>
    /// 作废主机上的会话。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    public void Invalidate(Guid hostId) => this.Remove(hostId);

    /// <summary>
    /// 移除主机上的会话并作废其连接。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    public void Remove(Guid hostId)
    {
        if (_entries.TryRemove(hostId, out var entry))
        {
            lock (entry)
            {
                Invalidate(entry);
            }
        }
    }

    /// <summary>
    /// 清理过期会话：回收超时的待唤醒、断开心跳超时的连接与空闲超久的边缘会话。
    /// </summary>
    /// <param name="retained">仍被外部持有的主机标识集合。</param>
    public void Sweep(IReadOnlySet<Guid> retained)
    {
        foreach (var (id, entry) in _entries)
        {
            if (!retained.Contains(id))
            {
                this.Remove(id);
                continue;
            }

            lock (entry)
            {
                var now = time.GetUtcNow();
                if (entry.Pending is { } pending && pending.Expires <= now)
                {
                    entry.Pending = null;
                    pending.Ready.TrySetCanceled();
                }

                if (entry.Session is not null
                    && (now - entry.LastSeen > TimeSpan.FromSeconds(16)
                        || (entry.Binding.Mode == "edge"
                            && entry.Leases == 0
                            && (now - entry.LastActivity) >= _idleTimeout)))
                {
                    Invalidate(entry);
                    entry.LastSeen = now;
                }
            }
        }
    }

    /// <summary>
    /// 连上 Agent 主机并返回其 Docker 客户端；必要时先唤醒边缘 Agent。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>Docker 客户端。</returns>
    public async Task<IDockerClient> ConnectAsync(Guid hostId, CancellationToken cancellationToken) =>
        (await this.WaitAsync(hostId, allowWake: true, cancellationToken).ConfigureAwait(false)).Client;

    /// <summary>
    /// 更新连接的 Docker 可达性。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="connectionId">连接标识。</param>
    /// <param name="reachable">是否可达。</param>
    public void UpdateDockerHealth(Guid hostId, string connectionId, bool reachable)
    {
        if (_entries.TryGetValue(hostId, out var entry))
        {
            lock (entry)
            {
                if (entry.Session?.Id == connectionId)
                {
                    entry.Reachable = reachable;
                }
            }
        }
    }

    /// <summary>
    /// 主动探测 Agent 通道后端 Docker 是否可达。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task ProbeAsync(Guid hostId, CancellationToken cancellationToken)
    {
        if (!_entries.TryGetValue(hostId, out var entry))
        {
            return;
        }

        Session? session;
        lock (entry)
        {
            session = entry.Session;
        }

        if (session is null)
        {
            return;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            await session.Client.System.PingAsync(timeout.Token).ConfigureAwait(false);
            this.UpdateDockerHealth(hostId, session.Id, true);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is IOException or HttpRequestException or OperationCanceledException or DockerApiException)
        {
            this.UpdateDockerHealth(hostId, session.Id, false);
        }
    }

    /// <summary>
    /// 释放全部会话。
    /// </summary>
    public void Dispose()
    {
        foreach (var id in _entries.Keys)
        {
            this.Remove(id);
        }
    }

    private async Task<Session> WaitAsync(Guid hostId, bool allowWake, CancellationToken cancellationToken)
    {
        if (!_entries.TryGetValue(hostId, out var entry))
        {
            throw Unreachable();
        }

        PendingWake pending;
        lock (entry)
        {
            if (entry.Session is { } current)
            {
                if (allowWake)
                {
                    entry.LastActivity = time.GetUtcNow();
                }

                return current;
            }

            if (!allowWake || entry.Binding.Enabled == 0 || entry.Binding.Mode != "edge"
                || entry.Binding.InstallationId is null || entry.Error)
            {
                throw Unreachable();
            }

            pending = entry.Pending ??= new PendingWake(
                Guid.NewGuid(),
                Guid.NewGuid(),
                time.GetUtcNow() + _wakeTimeout);
            pending.Waiters++;
        }

        try
        {
            return await pending.Ready.Task.WaitAsync(_wakeTimeout, time, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is TimeoutException or OperationCanceledException)
        {
            throw Unreachable();
        }
        finally
        {
            lock (entry)
            {
                if (--pending.Waiters == 0 && ReferenceEquals(entry.Pending, pending))
                {
                    entry.Pending = null;
                }
            }
        }
    }

    private static BusinessException Unreachable() =>
        BusinessException.HostUnreachable("Agent 管理会话不可用");

    private static void Invalidate(Entry entry)
    {
        var session = entry.Session;
        entry.Session = null;
        entry.Reachable = null;
        entry.Pending?.Ready.TrySetCanceled();
        entry.Pending = null;
        if (session is not null)
        {
            session.Tunnel.Dispose();
            session.Client.Dispose();
            session.Disconnect();
        }
    }

    private sealed class Entry(AgentBinding binding)
    {
        public AgentBinding Binding { get; set; } = binding;
        public Session? Session { get; set; }
        public PendingWake? Pending { get; set; }
        public DateTimeOffset? LastSeen { get; set; }
        public DateTimeOffset LastActivity { get; set; }
        public string? Version { get; set; }
        public bool Dialing { get; set; }
        public bool Error { get; set; }
        public bool? Reachable { get; set; }
        public int Leases { get; set; }
    }

    private sealed record Session(string Id, DockerTunnel Tunnel, IDockerClient Client, Action Disconnect);

    private sealed record PendingWake(Guid Ticket, Guid SessionId, DateTimeOffset Expires)
    {
        public TaskCompletionSource<Session> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Waiters { get; set; }
    }

    private sealed class Lease(Entry entry, TimeProvider time) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                lock (entry)
                {
                    entry.Leases--;
                    entry.LastActivity = time.GetUtcNow();
                }
            }
        }
    }

    private sealed class EmptyLease : IDisposable
    {
        public static EmptyLease Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}

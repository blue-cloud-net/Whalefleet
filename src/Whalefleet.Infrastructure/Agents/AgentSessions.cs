using System.Collections.Concurrent;

using Docker.DotNet;
using Microsoft.Extensions.Logging;

using Whalefleet.Agent.Transport;
using Whalefleet.Application.Abstractions.Agents;
using Whalefleet.Application.Common;
using Whalefleet.Core.Hosts;
using Whalefleet.Infrastructure.Docker;

namespace Whalefleet.Infrastructure.Agents;

public sealed class AgentSessions(TimeProvider time, ILogger<AgentSessions> logger, AgentConnectionStore store)
    : IAgentHostAccess, IDisposable
{
    private static readonly TimeSpan _wakeTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan _idleTimeout = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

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

    public async Task<IDockerClient> GetClientAsync(DockerHost host, CancellationToken cancellationToken)
    {
        var session = await this.WaitAsync(host.Id, !AgentAccessContext.ConnectedOnly, cancellationToken)
            .ConfigureAwait(false);
        return session.Client;
    }

    public Task RecordEngineAsync(DockerHost host, string engineId, CancellationToken cancellationToken) =>
        host.Type != DockerHostType.Agent && !String.IsNullOrWhiteSpace(engineId)
            ? store.RememberEngineAsync(host.Id, AgentEngineIdentity.Fingerprint(host), engineId, cancellationToken)
            : Task.CompletedTask;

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
                    || pending.Expires <= time.GetUtcNow() || pending.Ticket != ticket || pending.SessionId != sessionId)))
            {
                return false;
            }

            var tunnel = new DockerTunnel(sessionId, send);
            var session = new Session(connectionId, tunnel, AgentDockerTransport.CreateClient(tunnel, logger), disconnect);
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

    public void Invalidate(Guid hostId) => this.Remove(hostId);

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
                        || entry.Binding.Mode == "edge" && entry.Leases == 0 && now - entry.LastActivity >= _idleTimeout))
                {
                    Invalidate(entry);
                    entry.LastSeen = now;
                }
            }
        }
    }

    public async Task<IDockerClient> ConnectAsync(Guid hostId, CancellationToken cancellationToken) =>
        (await this.WaitAsync(hostId, allowWake: true, cancellationToken).ConfigureAwait(false)).Client;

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

            pending = entry.Pending ??= new PendingWake(Guid.NewGuid(), Guid.NewGuid(), time.GetUtcNow() + _wakeTimeout);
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
        public void Dispose() { }
    }
}

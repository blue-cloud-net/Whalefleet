using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;

using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

using Whalefleet.Agent.Transport;
using Whalefleet.Application.Abstractions.Metrics;
using Whalefleet.Infrastructure.Agents;

namespace Whalefleet.Api.Agents;

internal sealed class AgentConnectionWorker(
    AgentConnectionStore store,
    AgentSessions sessions,
    HostMetricsStore metrics,
    ILogger<AgentConnectionWorker> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, Dial> _direct = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            while (true)
            {
                await this.RefreshAsync(stoppingToken).ConfigureAwait(false);

                if (!await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        finally
        {
            foreach (var dial in _direct.Values)
            {
                await dial.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<AgentBinding> bindings = await store.ListAsync(cancellationToken).ConfigureAwait(false);
        var ids = new HashSet<Guid>();
        foreach (var binding in bindings)
        {
            ids.Add(binding.Id);
            sessions.Observe(binding);
            if (binding.Mode != "direct")
            {
                continue;
            }

            if (_direct.TryGetValue(binding.Id, out var old)
                && (old.Binding.Revision != binding.Revision || old.Binding.Enabled != binding.Enabled
                    || old.Binding.ProtectedCredential != binding.ProtectedCredential))
            {
                _direct.TryRemove(binding.Id, out _);
                await old.CancelAsync().ConfigureAwait(false);
            }

            if ((binding.Enabled != 0 || binding.RevokePending != 0) && binding.ProtectedCredential is not null
                && !_direct.ContainsKey(binding.Id))
            {
                var canceled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _direct[binding.Id] = new Dial(binding, canceled, this.RunDirectAsync(binding, canceled.Token));
            }
        }

        foreach (var (id, dial) in _direct)
        {
            if (!ids.Contains(id) && _direct.TryRemove(id, out _))
            {
                await dial.CancelAsync().ConfigureAwait(false);
            }
        }

        sessions.Sweep(ids);
        await Parallel.ForEachAsync(ids, new ParallelOptions
        {
            MaxDegreeOfParallelism = 8,
            CancellationToken = cancellationToken,
        }, async (id, token) => await sessions.ProbeAsync(id, token).ConfigureAwait(false)).ConfigureAwait(false);
    }

    private async Task RunDirectAsync(AgentBinding binding, CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromSeconds(1);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (binding.RevokePending != 0)
                {
                    if (binding.InstallationId is null)
                    {
                        await store.FinishRevocationAsync(binding, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    await this.RevokeDirectAsync(binding, cancellationToken).ConfigureAwait(false);
                    return;
                }

                sessions.SetDialState(binding.Id, dialing: true, error: false);
                await this.ConnectAsync(binding, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested
                && exception is IOException or HttpRequestException or HubException or OperationCanceledException
                    or System.Security.Cryptography.CryptographicException or ArgumentException)
            {
                sessions.SetDialState(binding.Id, dialing: false, error: true);
                logger.LogWarning("Agent {HostId} 连接失败（{ErrorType}）", binding.HostId, exception.GetType().Name);
            }

            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = TimeSpan.FromSeconds(Math.Min(30, delay.TotalSeconds * 2));
        }
    }

    private async Task ConnectAsync(AgentBinding binding, CancellationToken cancellationToken)
    {
        using var tls = new AgentTls(binding.AuthorityPem);
        var address = new Uri(new Uri(binding.Endpoint!), AgentProtocol.HubPath);
        var token = store.Unprotect(binding.ProtectedCredential!);
        await using var connection = new HubConnectionBuilder().WithUrl(address, options =>
        {
            options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            options.HttpMessageHandlerFactory = handler =>
                new SameOriginHandler(address, tls.ConfigureHandler(handler));
            options.WebSocketConfiguration = socket =>
                socket.RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
                    tls.Validate(certificate, chain, errors);
        }).Build();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await connection.StartAsync(timeout.Token).ConfigureAwait(false);
        var connectionId = connection.ConnectionId!;
        var sessionId = Guid.NewGuid();
        var identity = await connection.InvokeAsync<AgentIdentity>("Register",
            new AgentHandshake(sessionId, DockerTunnel.ProtocolVersion), timeout.Token).ConfigureAwait(false);

        if (identity.ProtocolVersion != DockerTunnel.ProtocolVersion
            || !await store.ClaimDirectAsync(binding, identity.InstallationId, timeout.Token).ConfigureAwait(false))
        {
            throw new HubException("Agent 安装身份或协议版本不匹配");
        }

        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connection.Closed += _ => stopped.CancelAsync();
        using var receiver = connection.On<TunnelFrame>(AgentProtocol.FrameMethod,
            frame => sessions.Receive(binding.Id, connectionId, frame));
        if (!sessions.Register(binding, null, sessionId, connectionId, identity,
            (frame, ct) => connection.SendAsync(AgentProtocol.FrameMethod, frame, ct),
            () => _ = stopped.CancelAsync()))
        {
            return;
        }

        try
        {
            while (!stopped.IsCancellationRequested)
            {
                await Task.Delay(AgentProtocol.Interval, stopped.Token).ConfigureAwait(false);
                var current = await connection
                    .InvokeAsync<AgentIdentity>("Heartbeat", stopped.Token)
                    .ConfigureAwait(false);
                if (current != identity)
                {
                    throw new HubException("Agent 安装身份已变化");
                }

                sessions.Heartbeat(binding.Id, connectionId);
                await this.PullHostMetricsAsync(connection, binding, stopped.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stopped.IsCancellationRequested)
        {
            // 已停止当前连接。
        }
        finally
        {
            sessions.Disconnected(binding.Id, connectionId);
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 向直连 Agent 拉取一次宿主机指标。
    /// </summary>
    /// <param name="connection">已建立的 Hub 连接。</param>
    /// <param name="binding">主机绑定。</param>
    /// <param name="cancellationToken">停止令牌。</param>
    /// <returns>任务。</returns>
    /// <remarks>
    /// <para><b>这里的异常必须吞掉</b>：<c>GetHostMetrics</c> 是 0.19.0 才有的新方法，
    /// 存量 Agent 上<b>不存在</b>这个方法——SignalR 会抛 <see cref="HubException"/>。
    /// 若让它逃出去，心跳循环就会中断 → 连接被拆 → <b>所有存量 Agent 一起被踢下线</b>。
    /// 一个「拿不到监控数据」的功能绝不该造成这个后果。</para>
    /// <para><b>取消异常不吞</b>：它意味着连接正在关闭，应当正常退出循环。</para>
    /// </remarks>
    private async Task PullHostMetricsAsync(
        HubConnection connection, AgentBinding binding, CancellationToken cancellationToken)
    {
        HostMetricsSample? sample = await HostMetricsPull.TryAsync(
            () => connection.InvokeAsync<HostMetricsSample>("GetHostMetrics", cancellationToken),
            logger).ConfigureAwait(false);

        if (sample is not null)
        {
            // 来源由**平台**判定：这条通道是平台主动拉取 ⇒ agent-direct。
            metrics.Record(binding.HostName, sample, HostMetricSources.AgentDirect);
        }
    }

    private async Task RevokeDirectAsync(AgentBinding binding, CancellationToken cancellationToken)
    {
        using var tls = new AgentTls(binding.AuthorityPem);
        using var http = new HttpClient(tls.ConfigureHandler(new HttpClientHandler()))
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            store.Unprotect(binding.ProtectedCredential!));
        var endpoint = new Uri(new Uri(binding.Endpoint!), AgentProtocol.RevokePath);
        using var response = await http.PostAsync(
            new UriBuilder(endpoint) { Query = $"installationId={binding.InstallationId}" }.Uri,
            content: null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            response.EnsureSuccessStatusCode();
        }

        await store.FinishRevocationAsync(binding, cancellationToken).ConfigureAwait(false);
    }

    private sealed record Dial(AgentBinding Binding, CancellationTokenSource Cancellation, Task Work)
    {
        public async Task CancelAsync()
        {
            await this.Cancellation.CancelAsync().ConfigureAwait(false);
            try
            {
                await this.Work.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (this.Cancellation.IsCancellationRequested)
            {
                // 配置已变化或服务正在关闭。
            }
            finally
            {
                this.Cancellation.Dispose();
            }
        }
    }

    private sealed class SameOriginHandler(Uri expected, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri is not { Scheme: "https" } target
                || !String.Equals(expected.Authority, target.Authority, StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpRequestException("Agent 协商目标发生变化");
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}

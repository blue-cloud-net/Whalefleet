using Docker.DotNet;
using Docker.DotNet.Models;

using Microsoft.Extensions.DependencyInjection;

using Whalefleet.Agent.Transport;
using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Metrics;
using Whalefleet.Core.Hosts;
using Whalefleet.Infrastructure.Agents;
using Whalefleet.Infrastructure.Metrics;

namespace Whalefleet.Api.Metrics;

/// <summary>
/// 平台**本地**宿主机指标采集的后台工作器（0.19 阶段二）。
/// </summary>
/// <remarks>
/// <para><b>它解决什么</b>：0.19 之前宿主机指标只能由 Agent 提供，
/// 没有 Agent 的本地 Socket 主机在页脚上永远是「—」。
/// 这个工作器让平台自己去读宿主视角的 <c>/proc</c>，把数据写进<b>那台主机</b>的条目。</para>
/// <para><b>默认关闭</b>：<c>LocalHostMetrics:Enabled=false</c> 时什么都不做。</para>
/// <para><b>独立于 <c>Metrics:Enabled</c></b>：后者管的是「要不要导出给 Prometheus」，
/// 本地采集管的是「站内界面有没有数据」——两者耦合会让关闭导出连带界面也没数据。</para>
/// <para><b>只写一台主机</b>：目标主机必须经<b>主机仓储</b>查出来并校验，
/// 绝不按配置字符串盲写，也绝不批量写。</para>
/// </remarks>
internal sealed class LocalHostMetricsWorker(
    IServiceScopeFactory scopeFactory,
    LocalHostMetricsCollector collector,
    HostMetricsStore store,
    LocalHostMetricsOptions options,
    IDockerClientFactory clientFactory,
    ILogger<LocalHostMetricsWorker> logger) : BackgroundService
{
    /// <summary>
    /// 引擎信息（DockerRootDir）的缓存时长。
    /// </summary>
    /// <remarks>
    /// 根目录不会频繁变，但每次采样都去问一次引擎是多余的往返。
    /// </remarks>
    private static readonly TimeSpan _engineRootCache = TimeSpan.FromMinutes(5);

    private string? _engineDockerRootDir;
    private DateTimeOffset _engineRootCheckedAt = DateTimeOffset.MinValue;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            return;
        }

        TimeSpan interval = TimeSpan.FromSeconds(Math.Clamp(options.IntervalSeconds, 5, 3600));

        using PeriodicTimer timer = new(interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            await this.CollectOnceAsync(stoppingToken).ConfigureAwait(false);

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// 采集一次并写入目标主机。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <remarks>
    /// <b>任何异常都在这里兜住</b>：采集失败不该把后台工作器带崩，
    /// 更不该影响其它主机指标的采集。
    /// </remarks>
    private async Task CollectOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            DockerHost? host = await this.ResolveTargetAsync(cancellationToken).ConfigureAwait(false);

            if (host is null)
            {
                return;
            }

            bool pathMismatch = await this.IsDiskPathMismatchedAsync(host, cancellationToken).ConfigureAwait(false);

            HostMetricsSample sample = collector.Collect(pathMismatch);

            store.Record(host.Name, sample, HostMetricSources.PlatformLocal);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogDebug(exception, "采集本地宿主机指标失败（采集是旁路）。");
        }
    }

    /// <summary>
    /// 解析并校验目标主机。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>目标主机；校验不通过时返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>为什么不直接用配置里的名字</b>：名字可以被改名、可以被指向另一台机器。
    /// 必须经主机仓储查出来，并确认它确实是本地 Socket 主机，才敢把宿主视角的数据写到它名下。
    /// </remarks>
    private async Task<DockerHost?> ResolveTargetAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = scopeFactory.CreateScope();

        var repository = scope.ServiceProvider.GetRequiredService<IHostRepository>();

        DockerHost? host = await repository.FindByNameAsync(options.HostName, cancellationToken).ConfigureAwait(false);

        if (host is null)
        {
            logger.LogWarning(
                "本地指标采集的目标主机 {HostName} 不存在，已跳过采集。",
                options.HostName);
            return null;
        }

        if (host.Type != DockerHostType.Socket)
        {
            logger.LogWarning(
                "本地指标采集的目标主机 {HostName} 不是本地 Socket 主机（类型 {Type}），已跳过采集。",
                host.Name,
                host.Type);
            return null;
        }

        if (!String.IsNullOrWhiteSpace(options.ExpectedEndpoint)
            && !EndpointMatches(host.Endpoint.Value, options.ExpectedEndpoint))
        {
            logger.LogWarning(
                "本地指标采集的目标主机 {HostName} 的端点 {Endpoint} 与配置的 {Expected} 不一致，已跳过采集。",
                host.Name,
                host.Endpoint.Value,
                options.ExpectedEndpoint);
            return null;
        }

        return host;
    }

    /// <summary>
    /// 端点是否一致（忽略末尾斜杠与大小写）。
    /// </summary>
    /// <param name="actual">主机条目里的端点。</param>
    /// <param name="expected">配置的端点。</param>
    /// <returns>一致返回 <see langword="true"/>。</returns>
    private static bool EndpointMatches(string actual, string expected)
    {
        static string Normalize(string value) => value.Trim().TrimEnd('/').ToLowerInvariant();

        return String.Equals(Normalize(actual), Normalize(expected), StringComparison.Ordinal);
    }

    /// <summary>
    /// 磁盘探针与 Docker 数据根目录是否不在同一个文件系统。
    /// </summary>
    /// <param name="host">目标主机。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>不一致返回 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>拿不到引擎信息时一律判为「一致」</b>：无法证明不一致 ≠ 已经不一致。
    /// 把「查不到」当成「不一致」会让磁盘项永远显示 <c>path-mismatch</c>，
    /// 而真正的原因（探针根本没挂进来）反而被掩盖了。
    /// </remarks>
    private async Task<bool> IsDiskPathMismatchedAsync(DockerHost host, CancellationToken cancellationToken)
    {
        if (String.IsNullOrWhiteSpace(options.DockerRootDir))
        {
            // 没有声明探针对应的宿主路径 ⇒ 无从核对。
            return false;
        }

        string? engineRoot = await this.GetEngineDockerRootDirAsync(host, cancellationToken).ConfigureAwait(false);

        if (String.IsNullOrWhiteSpace(engineRoot))
        {
            return false;
        }

        return !PathsEqual(engineRoot, options.DockerRootDir);
    }

    /// <summary>
    /// 取引擎自报的数据根目录（带缓存）。
    /// </summary>
    /// <param name="host">目标主机。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>数据根目录；取不到时为 <see langword="null"/>。</returns>
    private async Task<string?> GetEngineDockerRootDirAsync(DockerHost host, CancellationToken cancellationToken)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;

        if (this._engineRootCheckedAt + _engineRootCache > now && this._engineDockerRootDir is not null)
        {
            return this._engineDockerRootDir;
        }

        string? root = null;

        try
        {
            using IDockerClient client = clientFactory.CreateClient(DockerHostConnection.From(host));

            SystemInfoResponse info =
                await client.System.GetSystemInfoAsync(cancellationToken).ConfigureAwait(false);

            root = info.DockerRootDir;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogDebug(exception, "读取引擎的 DockerRootDir 失败（无法核对磁盘探针）。");
            root = null;
        }

        this._engineDockerRootDir = root;
        this._engineRootCheckedAt = now;

        return root;
    }

    /// <summary>
    /// 两个 Linux 路径是否指向同一个位置（忽略末尾斜杠）。
    /// </summary>
    /// <param name="left">左路径。</param>
    /// <param name="right">右路径。</param>
    /// <returns>相同返回 <see langword="true"/>。</returns>
    private static bool PathsEqual(string left, string right)
    {
        static string Normalize(string value) => value.Trim().TrimEnd('/');

        return String.Equals(Normalize(left), Normalize(right), StringComparison.Ordinal);
    }
}

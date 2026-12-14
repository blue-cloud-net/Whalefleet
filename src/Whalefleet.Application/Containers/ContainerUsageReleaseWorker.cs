using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Whalefleet.Application.Containers;

/// <summary>
/// 容器占用订阅的空闲清理工作器（0.19.0 容器使用状态页）。
/// </summary>
/// <remarks>
/// <para><b>为什么必须有它</b>：聚合器长期持有采样订阅（否则容器 CPU% 永远拿不到有效前帧），
/// 而「查过一次就走」的主机会因此永久占着到 Docker 守护进程的 stats 长连接。
/// 只在查询时判断空闲是不够的——没人再查的主机，也就没有人再去释放它。</para>
/// <para><b>为什么不放在请求路径里</b>：释放动作会退订并等待消费任务收尾，
/// 放进请求路径会让「打开页面」变慢，而且页面打开期间根本不该有释放发生。</para>
/// </remarks>
public sealed class ContainerUsageReleaseWorker(
    ContainerUsageAggregator aggregator,
    IOptions<UsageOptions> options,
    ILogger<ContainerUsageReleaseWorker> logger) : BackgroundService
{
    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await aggregator.ReleaseAllAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "进程停止时释放容器占用订阅失败");
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(options.Value.ReleaseSweepSeconds);
        using var timer = new PeriodicTimer(interval);

        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await aggregator.ReleaseIdleHostsAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "容器占用订阅的空闲清理失败");
            }
        }
    }
}

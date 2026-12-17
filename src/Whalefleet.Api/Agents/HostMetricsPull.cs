using System.Text.Json;

using Microsoft.AspNetCore.SignalR;

using Whalefleet.Agent.Transport;

namespace Whalefleet.Api.Agents;

/// <summary>
/// 向直连 Agent 拉取宿主机指标的<b>容错封装</b>。
/// </summary>
/// <remarks>
/// <para><b>为什么单独抽出来</b>：这段逻辑真正的风险不是「拉不到指标」，
/// 而是「拉不到指标时把整条连接拆掉」——异常一旦逃出心跳循环，
/// 连接被断、Agent 被踢下线，<b>所有存量 Agent（哪怕是老版本、根本没这个方法）一起遭殃</b>。
/// 一个「拿不到监控数据」的功能绝不该造成这个后果。</para>
/// <para><b>抽成独立单元后怎么测</b>：直接喂一个「必定抛异常」的委托，
/// 断言它<b>不会</b>把异常抛出去即可——不需要真的架一个老版本 Agent。</para>
/// </remarks>
internal static class HostMetricsPull
{
    /// <summary>
    /// 尝试拉取一次宿主机指标。
    /// </summary>
    /// <param name="invoke">实际的拉取动作。</param>
    /// <param name="logger">日志。</param>
    /// <returns>采样；拉不到时返回 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="invoke"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para><b>吞掉哪些异常</b>：<see cref="HubException"/>（老版本 Agent 没有这个方法、
    /// 或服务端执行失败）、<see cref="InvalidOperationException"/>（连接已断开）、
    /// <see cref="JsonException"/>（载荷版本对不上）、<see cref="ArgumentException"/>（指标名或标签不合法）。</para>
    /// <para><b>不吞取消异常</b>：<see cref="OperationCanceledException"/> 意味着连接正在关闭，
    /// 应当正常退出心跳循环，而不是被当成「拿不到指标」继续跑。</para>
    /// </remarks>
    public static async Task<HostMetricsSample?> TryAsync(
        Func<Task<HostMetricsSample>> invoke, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(invoke);
        ArgumentNullException.ThrowIfNull(logger);

        try
        {
            return await invoke().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HubException or InvalidOperationException or JsonException
            or ArgumentException)
        {
            logger.LogDebug(exception, "Agent 不支持宿主机指标上报（已忽略）。");
            return null;
        }
    }
}

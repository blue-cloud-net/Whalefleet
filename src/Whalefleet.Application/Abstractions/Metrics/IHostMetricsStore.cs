namespace Whalefleet.Application.Abstractions.Metrics;

/// <summary>
/// 宿主机指标的只读存储抽象。
/// </summary>
/// <remarks>
/// <para><b>为什么是抽象</b>：宿主机指标由 Agent 上报（边缘模式）或平台拉取（直连模式），
/// 两者都在<b>基础设施层</b>与外部系统打交道；应用层只需要「读某台主机的最近一次采样」，
/// 不该知道数据是怎么来的。</para>
/// <para><b>按主机名索引</b>：接口层的 <c>hostId</c> 就是主机名
/// （见 <c>AGENTS.md</c> 的路由约定），因此这里用主机名做键，
/// 免得每次读都要先解析一遍主键。</para>
/// </remarks>
public interface IHostMetricsStore
{
    /// <summary>
    /// 取某主机的最近一次采样。
    /// </summary>
    /// <param name="hostName">主机名。</param>
    /// <returns>最近一次采样；从未上报过返回 <see langword="null"/>。</returns>
    HostMetricsSnapshot? Latest(string hostName);

    /// <summary>
    /// 取某主机最近的采样历史（由旧到新）。
    /// </summary>
    /// <param name="hostName">主机名。</param>
    /// <returns>历史采样；从未上报过返回空数组。</returns>
    HostMetricsSnapshot[] History(string hostName);

    /// <summary>
    /// 取某主机最近一次采样的<b>接收时刻</b>。
    /// </summary>
    /// <param name="hostName">主机名。</param>
    /// <returns>接收时刻；从未上报过返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>接收时刻不是采样时刻</b>：Agent 采到的 <c>TimeSeconds</c> 是它自己机器上的时钟，
    /// 两台机器的时钟可能对不上。用平台自己收到数据的时间，「数据有多旧」才有统一口径。
    /// </remarks>
    DateTimeOffset? LastSeen(string hostName);
}
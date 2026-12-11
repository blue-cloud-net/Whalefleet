namespace Whalefleet.Application.Containers;

/// <summary>
/// 容器占用聚合选项（配置节 <c>Usage</c>）。
/// </summary>
/// <remarks>
/// <para><b>为什么是独立的一节</b>：不挂在 <c>Metrics</c> 节下——那个开关管的是
/// 「要不要把指标暴露给采集器」（<c>Metrics:Enabled=false</c> 时 <c>/metrics</c> 直接 404），
/// 而站内占用页与 Prometheus 导出**无关**：关掉导出只是不给采集器看，站内页面照常有数据。
/// 挂在它下面会让页面在默认配置下永远空白。</para>
/// <para><b>为什么上限是 100</b>：每个被采样的容器占一条到 Docker 守护进程的 stats 长连接。
/// 没有上限时，一台上千容器的机器会把守护进程拖垮。取值与
/// <c>Alerts:MaxMonitoredContainersPerHost</c> 同量级，两者的成本结构是一样的。</para>
/// </remarks>
public sealed class UsageOptions
{
    /// <summary>
    /// 配置节名。
    /// </summary>
    public const string SectionName = "Usage";

    /// <summary>
    /// 单台主机采样上限的**默认值**（100）。
    /// </summary>
    /// <remarks>
    /// 单独提成常量，是为了让「默认上限」在代码与测试里只有一个出处——
    /// 集成测试要按它断言截断语义（可见运行中容器数超过它才算被截断）。
    /// </remarks>
    public const int DefaultMaxContainersPerHost = 100;

    /// <summary>
    /// 单次请求最多能取多少个容器的短时历史的**默认值**（100）。
    /// </summary>
    /// <remarks>
    /// 单独提成常量，是为了让「默认上限」在代码与测试里只有一个出处。
    /// </remarks>
    public const int DefaultMaxHistoryContainers = 100;

    /// <summary>
    /// 单次请求最多能取多少个容器的短时历史。
    /// </summary>
    /// <remarks>
    /// <para><b>为什么从 6 放宽</b>：趋势图的默认口径是「画全部容器」，
    /// 上限停在 6 会让「默认画全部」变成「默认画前 6 个」——名义与实际不符。</para>
    /// <para><b>为什么仍然是服务端兜底</b>：前端的约定不是契约，请求体是客户端可控的；
    /// 不截断就等于允许一次请求拷走整台机器的采样缓冲。</para>
    /// <para><b>为什么默认取 100</b>：历史只来自**已经被采样**的容器，
    /// 而每台主机最多采样 <see cref="DefaultMaxContainersPerHost"/> 个，
    /// 所以默认配置下这道闸几乎不会被触发——但它仍然是一道防滥用的闸。</para>
    /// </remarks>
    public int MaxHistoryContainers { get; set; } = DefaultMaxHistoryContainers;

    /// <summary>
    /// 单台主机最多同时采样多少个容器。
    /// </summary>
    /// <remarks>
    /// 超出上限时按「可见列表 + 已有订阅优先」的顺序取前 N 个，
    /// 并在响应里标记<b>截断</b>——界面必须如实说明只统计了其中一部分。
    /// </remarks>
    public int MaxContainersPerHost { get; set; } = DefaultMaxContainersPerHost;

    /// <summary>
    /// 主机空闲多久之后释放它的采样订阅（分钟）。
    /// </summary>
    /// <remarks>
    /// 空闲释放是为了不让「查过一次就走」的主机永久占着 Docker 流。
    /// 取值不宜太小：释放后再次查看要重新订阅，采样要从零开始攒，
    /// 页面上的数字会先是「采集中」。
    /// </remarks>
    public int HostIdleReleaseMinutes { get; set; } = 5;

    /// <summary>
    /// 空闲清理的扫描间隔（秒）。
    /// </summary>
    public int ReleaseSweepSeconds { get; set; } = 60;

    /// <summary>
    /// 配置是否合法。
    /// </summary>
    /// <returns>合法返回 <see langword="true"/>。</returns>
    public bool IsValid() =>
        this.MaxContainersPerHost > 0
        && this.MaxHistoryContainers > 0
        && this.HostIdleReleaseMinutes > 0
        && this.ReleaseSweepSeconds > 0;
}

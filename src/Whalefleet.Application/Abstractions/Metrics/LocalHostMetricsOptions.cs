namespace Whalefleet.Application.Abstractions.Metrics;

/// <summary>
/// 平台**本地**宿主机指标采集的选项（配置节 <c>LocalHostMetrics</c>，0.19 阶段二）。
/// </summary>
/// <remarks>
/// <para><b>为什么需要它</b>：0.19 之前，宿主机指标只能由 Agent 提供——
/// 没有 Agent 的本地 Socket 主机，页脚上永远是「—」。
/// 这组选项描述「平台自己去采哪台主机的指标、探针挂在哪儿」。</para>
/// <para><b>默认关闭</b>：本地采集要读宿主的 <c>/proc</c>，那是**宿主视角**的数据；
/// 没挂只读映射时它只会给出「没挂载」的缺值原因，不会给出假数字。</para>
/// <para><b>为什么放在应用层</b>：Api 负责读配置与编排后台工作器，
/// Infrastructure 负责真正去读文件——两边都要看同一份选项，所以它不能落在某一层里。</para>
/// </remarks>
public sealed class LocalHostMetricsOptions
{
    /// <summary>
    /// 配置节名。
    /// </summary>
    public const string SectionName = "LocalHostMetrics";

    /// <summary>
    /// 是否启用本地采集。
    /// </summary>
    /// <remarks>
    /// <b>默认关闭</b>，且<b>独立于 <c>Metrics:Enabled</c></b>：
    /// 后者管的是「要不要把指标导出给 Prometheus」，本地采集管的是「站内界面有没有数据」。
    /// 两者耦合 ⇒ 关闭导出就会连带界面也拿不到数据。
    /// </remarks>
    public bool Enabled { get; set; }

    /// <summary>
    /// 目标主机名（主机在 <c>hosts</c> 表里的显示名）。
    /// </summary>
    /// <remarks>
    /// <b>只写这一台</b>：本地采集绝不批量写——否则一次配置失误就会把
    /// 平台自己的视角写到别人的主机名下。
    /// </remarks>
    public string HostName { get; set; } = "local";

    /// <summary>
    /// 期望的目标主机端点（留空则只校验主机类型）。
    /// </summary>
    /// <remarks>
    /// 平台容器里挂的是**宿主**的 socket，而主机条目里记的是端点字符串；
    /// 两者不一致时（例如条目指向另一台机器的 TCP 端点），
    /// 本地采集采到的根本不是那台机器的数据 ⇒ 必须拒绝。
    /// </remarks>
    public string ExpectedEndpoint { get; set; } = string.Empty;

    /// <summary>
    /// 采样间隔（秒）。
    /// </summary>
    /// <remarks>
    /// 默认 15 秒：与边缘模式的上报周期一致，也与前端 15 秒的刷新节奏对齐。
    /// </remarks>
    public int IntervalSeconds { get; set; } = 15;

    /// <summary>
    /// 磁盘探针目录（**容器内**路径）。
    /// </summary>
    /// <remarks>
    /// 部署时把宿主上的一个目录（须与 Docker 数据根目录同一文件系统）只读挂到这里。
    /// 对它做 <c>statvfs</c> 拿到的就是那个文件系统的容量口径。
    /// </remarks>
    public string DiskProbePath { get; set; } = "/run/host-metrics/disk-probe";

    /// <summary>
    /// 探针目录对应的**宿主路径**（例如 <c>/var/lib/docker</c>）。
    /// </summary>
    /// <remarks>
    /// 用来和引擎自报的 <c>DockerRootDir</c> 核对：
    /// 两者不一致 ⇒ 探针量的是别的文件系统 ⇒ 磁盘项标 <c>path-mismatch</c>，
    /// 而不是给出一个「看起来很像但其实是别的盘」的百分比。
    /// 留空则跳过这项核对（此时无法证明一致，也无法证明不一致）。
    /// </remarks>
    public string DockerRootDir { get; set; } = string.Empty;

    /// <summary>
    /// 网卡累计字节文件（**容器内**路径）。
    /// </summary>
    /// <remarks>
    /// 必须是宿主 <c>/proc/1/net/dev</c> 的只读映射：
    /// 容器自己的 <c>/proc/net/dev</c> 是**容器 netns** 的视图，
    /// 拿它算网速会得到一个与宿主无关的数字。
    /// </remarks>
    public string NetworkDevicePath { get; set; } = "/run/host-metrics/net/dev";

    /// <summary>
    /// 参与聚合的网卡名（留空则按「排除回环与虚拟网卡」的默认规则）。
    /// </summary>
    /// <remarks>
    /// bond 环境下真实出口是 <c>bond0</c>，而它的成员名带虚拟前缀会被默认规则排除；
    /// 这时由部署者点名更可靠。
    /// </remarks>
    public string[] NetworkInterfaces { get; init; } = [];}

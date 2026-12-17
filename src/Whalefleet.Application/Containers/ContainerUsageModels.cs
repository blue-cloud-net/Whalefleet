namespace Whalefleet.Application.Containers;

/// <summary>
/// 单个容器的占用条目。
/// </summary>
/// <param name="ContainerId">容器标识。</param>
/// <param name="ContainerName">容器名。</param>
/// <param name="Image">镜像名。</param>
/// <param name="State">容器状态（如 <c>running</c>）。</param>
/// <param name="CpuPercent">
/// CPU 占用百分比（<b>单核 100%</b>，多核可超过 100）。
/// 首帧尚未到达时为 <see langword="null"/>。
/// </param>
/// <param name="MemoryUsage">内存占用字节数；未采到时为 <see langword="null"/>。</param>
/// <param name="MemoryLimit">
/// 内存上限字节数；守护进程未设限时为 <b>0</b>（不是 <see langword="null"/>），
/// 未采到时为 <see langword="null"/>。
/// </param>
/// <param name="NetworkRxBytesPerSecond">
/// 接收速率（字节/秒）。需要前后两帧才能算出，因此**首帧为 <see langword="null"/>**。
/// </param>
/// <param name="NetworkTxBytesPerSecond">发送速率（字节/秒）；首帧同样为 <see langword="null"/>。</param>
/// <param name="DiskReadBytesPerSecond">
/// 磁盘读取速率（字节/秒）；首帧与「守护进程未给 blkio」时为 <see langword="null"/>。
/// </param>
/// <param name="DiskWriteBytesPerSecond">磁盘写入速率（字节/秒）；口径与读取一致。</param>
/// <param name="SampleTimestamp">采样时刻（UTC）；未采到时为 <see langword="null"/>。</param>
/// <remarks>
/// <para><b>为什么值可以是 null</b>：订阅刚建立时采样泵可能还没跑出第一帧，
/// 此时容器**确实存在且正在运行**，只是「还没采到数」。
/// 这与「采不到」是两件事——界面要显示「采集中」而不是 0，也不是「—」。</para>
/// <para><b>为什么 CPU 是百分比而 Prometheus 侧是累计秒</b>：两者口径不同、不可换算。
/// 本条目是站内口径（可直接显示），Prometheus 的 <c>container_*</c> 序列是 cAdvisor 累计量口径。</para>
/// </remarks>
public sealed record ContainerUsageEntry(
    string ContainerId,
    string ContainerName,
    string Image,
    string State,
    double? CpuPercent,
    long? MemoryUsage,
    long? MemoryLimit,
    double? NetworkRxBytesPerSecond,
    double? NetworkTxBytesPerSecond,
    double? DiskReadBytesPerSecond,
    double? DiskWriteBytesPerSecond,
    DateTimeOffset? SampleTimestamp);

/// <summary>
/// 一台主机的容器占用快照。
/// </summary>
/// <param name="Containers">
/// 返回的容器条目——**已按筛选条件收敛**，且只含**订阅成功**的容器。
/// </param>
/// <param name="SampledCount">实际建立采样订阅的容器数（**采样范围**口径，不受筛选影响）。</param>
/// <param name="RunningCount">当前用户**可见**的运行中容器数（**采样范围**口径，不受筛选影响）。</param>
/// <param name="MatchedRunningCount">可见运行中容器里**命中筛选条件**的数量。</param>
/// <param name="Truncated">
/// 是否因为**超过每主机采样上限**而被截断。
/// ⚠️ **订阅失败不算截断**：那种情况只体现为「<paramref name="SampledCount"/> 小于
/// <paramref name="RunningCount"/>」——否则界面会在上限远未达到时也提示「已达采样上限」。
/// </param>
/// <param name="History">
/// 短时采样历史（按容器分组，组内按采样时刻升序）。
/// 只在请求带了 <see cref="ContainerUsageRequest.HistoryContainerIds"/>
/// 或 <see cref="ContainerUsageRequest.HistoryAllContainers"/> 时才有内容。
/// </param>
/// <param name="HistoryTruncated">
/// 历史是否因为**超过单次历史上限**而被截断。
/// ⚠️ **必须如实标注**：客户端请求「全部容器」时若悄悄只给一部分，
/// 界面会把「前 N 个」画成「全部」——那是**说谎**。
/// </param>
/// <remarks>
/// <para><b>为什么两个计数要分开</b>：<paramref name="RunningCount"/> 是可见的运行中容器总数，
/// <paramref name="SampledCount"/> 是实际在采样的那部分。两者不等说明<b>采样覆盖率不足</b>，
/// 界面必须如实标注——把「采样了 100 个」说成「全机 100 个」是失实。</para>
/// <para><b>为什么不可见的容器不计入任何计数</b>：容器级权限过滤先于计数，
/// 否则「不可见容器有多少个」本身就是信息泄露。</para>
/// <para><b>为什么筛选不改变采样范围</b>：<paramref name="RunningCount"/> 与
/// <paramref name="SampledCount"/> 始终描述**同一批**容器（可见运行中全集），
/// 筛选只影响 <paramref name="Containers"/> 与 <paramref name="MatchedRunningCount"/>。
/// 这样换筛选条件时不会让同一主机的共享采样名额来回分配（Docker 流反复开关），
/// 也不会让「采样覆盖率」这个指标随筛选条件漂移。</para>
/// </remarks>
public sealed record ContainerUsageResult(
    IReadOnlyList<ContainerUsageEntry> Containers,
    int SampledCount,
    int RunningCount,
    int MatchedRunningCount,
    bool Truncated,
    bool HistoryTruncated,
    IReadOnlyList<ContainerUsageHistory> History);

/// <summary>
/// 一个容器的短时采样历史。
/// </summary>
/// <param name="ContainerId">容器标识。</param>
/// <param name="Samples">采样点，按采样时刻**升序**（旧 → 新）。</param>
/// <remarks>
/// <b>为什么只给已有缓冲、不新建订阅</b>：读历史本身不该产生 Docker 流。
/// 读取的是共享采样器**已经在跑**的那个环形缓冲，因此这个容器一定已经在被采样，
/// 界面上的「趋势」与「当前」看到的是同一份数据。
/// </remarks>
public sealed record ContainerUsageHistory(
    string ContainerId,
    IReadOnlyList<ContainerUsageSample> Samples);

/// <summary>
/// 短时历史里的一个采样点。
/// </summary>
/// <param name="Timestamp">采样时刻（UTC）。</param>
/// <param name="CpuPercent">CPU 占用百分比（单核 100%，多核可超过 100）。</param>
/// <param name="MemoryUsage">内存占用字节数。</param>
/// <param name="MemoryLimit">内存上限字节数；守护进程未设限时为 0。</param>
/// <param name="NetworkRxBytesPerSecond">接收速率（字节/秒）；首帧为 <see langword="null"/>。</param>
/// <param name="NetworkTxBytesPerSecond">发送速率（字节/秒）；首帧为 <see langword="null"/>。</param>
/// <param name="DiskReadBytesPerSecond">磁盘读取速率（字节/秒）；首帧为 <see langword="null"/>。</param>
/// <param name="DiskWriteBytesPerSecond">磁盘写入速率（字节/秒）；首帧为 <see langword="null"/>。</param>
/// <remarks>
/// <b>字段口径与 <see cref="ContainerUsageEntry"/> 完全一致</b>——
/// 趋势图与当前对比必须能互相印证，两套口径会让「图上是 80%、表里是 20%」这种矛盾无法排查。
/// </remarks>
public sealed record ContainerUsageSample(
    DateTimeOffset Timestamp,
    double? CpuPercent,
    long? MemoryUsage,
    long? MemoryLimit,
    double? NetworkRxBytesPerSecond,
    double? NetworkTxBytesPerSecond,
    double? DiskReadBytesPerSecond,
    double? DiskWriteBytesPerSecond);

/// <summary>
/// 容器占用查询请求（**全部字段可选**）。
/// </summary>
/// <remarks>
/// <para><b>为什么可以整个请求体都不带</b>：这个端点历史上就是「无 Body 的 POST」，
/// 既有调用方（脚本、监控、旧版前端）都在用它。加了筛选能力之后，
/// <b>不带请求体必须仍然能用</b>，否则那批调用方会直接 400。</para>
/// </remarks>
public sealed record ContainerUsageRequest
{
    /// <summary>
    /// 关键字筛选：按容器名 / 镜像名 / 容器 ID 模糊匹配（不区分大小写）。
    /// </summary>
    /// <remarks>
    /// 与容器列表的搜索**同一套语义**（复用 <c>ContainerService</c> 的匹配规则），
    /// 免得「列表里搜得到、占用页搜不到」。
    /// </remarks>
    public string? Search { get; init; }

    /// <summary>
    /// Docker 标签筛选：键名或 <c>键=值</c>，区分大小写。
    /// </summary>
    /// <remarks>
    /// 与关键字筛选**可叠加**（同时给两个就是「两个条件都满足」）。
    /// </remarks>
    public string? Label { get; init; }

    /// <summary>
    /// 要取短时历史的容器标识。
    /// </summary>
    /// <remarks>
    /// <para><b>只有趋势视图才需要它</b>：当前对比用的是快照里已有的值。</para>
    /// <para><b>最多 <see cref="UsageOptions.MaxHistoryContainers"/> 个</b>，
    /// 且只对**当前结果里**的容器生效——其余的（未授权、未命中筛选、未被采样）
    /// 一律不返回，授权过滤不能因为「换个字段读历史」而漏掉。</para>
    /// </remarks>
    public IReadOnlyList<string>? HistoryContainerIds { get; init; }

    /// <summary>
    /// 是否要取**当前结果里全部容器**的短时历史。
    /// </summary>
    /// <remarks>
    /// <para><b>与 <see cref="HistoryContainerIds"/> 的关系</b>：
    /// 点名优先——两者都给时以点名为准；只给本项时按「结果里的全部容器」返回。</para>
    /// <para><b>为什么要有这个开关</b>：趋势图的默认口径是「画全部容器」，
    /// 前端不该为了画一张图先拼出几十个容器 ID。
    /// 而「不要历史」与「要全部历史」必须能区分开，
    /// 所以不能用「列表为空」来表达后者——那是「不请求历史」。</para>
    /// <para>同样受 <see cref="UsageOptions.MaxHistoryContainers"/> 兜底；
    /// 被截断时响应里的 <see cref="ContainerUsageResult.HistoryTruncated"/> 为真。</para>
    /// </remarks>
    public bool HistoryAllContainers { get; init; }
}

/// <summary>
/// 一台主机的容器占用**取数范围**。
/// </summary>
/// <param name="Running">可见的运行中容器全集（**采样范围**）。</param>
/// <param name="Matched">命中筛选条件的可见运行中容器（**展示范围**）。</param>
/// <remarks>
/// <b>为什么分成两段</b>：采样范围决定「谁在被采样」，展示范围决定「谁出现在界面上」。
/// 两者分开，筛选才不会让同一主机的共享采样名额来回分配。
/// </remarks>
public sealed record ContainerUsageScope(
    IReadOnlyList<ContainerSummary> Running,
    IReadOnlyList<ContainerSummary> Matched)
{
    /// <summary>
    /// 可见运行中容器总数（采样范围）。
    /// </summary>
    public int RunningCount => this.Running.Count;

    /// <summary>
    /// 命中筛选条件的可见运行中容器数（展示范围）。
    /// </summary>
    public int MatchedCount => this.Matched.Count;
}

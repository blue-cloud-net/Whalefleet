namespace Whalefleet.Application.Abstractions.Metrics;

/// <summary>
/// 一项指标的状态（0.19 阶段二）。
/// </summary>
/// <param name="Item">指标名（见 <see cref="HostMetricItems"/>）。</param>
/// <param name="State">状态（见 <see cref="HostMetricStates"/>）。</param>
/// <param name="Reason">原因码（见 <see cref="HostMetricReasons"/>）；无原因时为 <see langword="null"/>。</param>
/// <remarks>
/// <para><b>为什么要逐项给状态</b>：五项指标的采集条件完全不同——
/// CPU / 内存 / 负载只要能读到 <c>/proc</c> 就有，磁盘要挂到 Docker 数据根目录，
/// 网络还要点名出口网卡。把它们压成一个「有没有数据」的布尔值，
/// 界面就只能显示同一句「暂无数据」，用户既不知道该等还是该动手，也不知道该找谁。</para>
/// <para><b>状态与原因码都用字符串</b>：枚举在 SignalR 的 JSON 协议里默认按数字传输，
/// 两端版本不一致时数字的含义会漂。字符串则可以「不认识就当未知」。</para>
/// </remarks>
public sealed record HostMetricsItemStatus(string Item, string State, string? Reason = null);

/// <summary>
/// 指标项名。
/// </summary>
public static class HostMetricItems
{
    public const string Cpu = "cpu";
    public const string Memory = "memory";
    public const string Load = "load";
    public const string Disk = "disk";
    public const string Network = "network";
}

/// <summary>
/// 指标状态。
/// </summary>
public static class HostMetricStates
{
    /// <summary>有可用读数。</summary>
    public const string Ok = "ok";

    /// <summary>这一项没采到（有具体原因码说明为什么）。</summary>
    public const string Missing = "missing";

    /// <summary>当前平台 / 部署方式不支持这一项。</summary>
    public const string Unsupported = "unsupported";

    /// <summary>还需要下一份样本才能算出（区间型指标的第一帧）。</summary>
    public const string AwaitingSample = "awaiting-sample";

    /// <summary>采集未开启。</summary>
    public const string Disabled = "disabled";

    /// <summary>采集过程出错。</summary>
    public const string Failed = "failed";
}

/// <summary>
/// 缺值原因码。
/// </summary>
/// <remarks>
/// 这些码是<b>给界面看的</b>：界面据此给出一句人话或一个配置帮助入口，
/// 而不是把「不知道」统统显示成同一句「暂无数据」。
/// </remarks>
public static class HostMetricReasons
{
    /// <summary>采集未开启（配置里 <c>Enabled=false</c>）。</summary>
    public const string CollectionDisabled = "collection-disabled";

    /// <summary>缺少只读映射（容器里那个路径根本不存在）。</summary>
    public const string NotMounted = "not-mounted";

    /// <summary>权限不足（映射存在但读不了）。</summary>
    public const string PermissionDenied = "permission-denied";

    /// <summary>路径配置与实际不符（挂的目录不是 Docker 数据根目录所在的文件系统）。</summary>
    public const string PathMismatch = "path-mismatch";

    /// <summary>配置的网卡不存在。</summary>
    public const string InterfaceMissing = "interface-missing";

    /// <summary>旧 Agent 不具备该能力。</summary>
    public const string AgentTooOld = "agent-too-old";

    /// <summary>当前平台 / 部署方式不支持该采集。</summary>
    public const string UnsupportedPlatform = "unsupported-platform";

    /// <summary>还需要下一份样本才能算出。</summary>
    public const string AwaitingSample = "awaiting-sample";

    /// <summary>内容解析失败。</summary>
    public const string ParseFailed = "parse-failed";
}

/// <summary>
/// 采集来源。
/// </summary>
public static class HostMetricSources
{
    /// <summary>平台容器内的本地采集（Linux 本地 Socket 主机）。</summary>
    public const string PlatformLocal = "platform-local";

    /// <summary>Agent 直连（平台主动拉取）。</summary>
    public const string AgentDirect = "agent-direct";

    /// <summary>Agent Edge（Agent 主动上报）。</summary>
    public const string AgentEdge = "agent-edge";
}

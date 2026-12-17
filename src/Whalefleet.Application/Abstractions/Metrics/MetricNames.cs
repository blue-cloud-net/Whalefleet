namespace Whalefleet.Application.Abstractions.Metrics;

/// <summary>
/// 单个指标的登记项。
/// </summary>
/// <param name="Name">指标名。</param>
/// <param name="Type">指标类型。</param>
/// <param name="AllowedLabelNames">该指标<b>允许</b>的标签名（逐指标声明，不是全局放行）。</param>
/// <param name="Help">Prometheus <c>HELP</c> 文本。</param>
public sealed record MetricDefinition(
    string Name,
    MetricType Type,
    IReadOnlyList<string> AllowedLabelNames,
    string Help);

/// <summary>
/// 指标名与标签名的<b>唯一登记处</b>。
/// </summary>
/// <remarks>
/// <para><b>为什么要登记</b>：指标名写错、标签名写错（例如不小心把容器 ID 当标签）在本层<b>直接抛异常</b>，
/// 于是这类错误在<b>测试里就红</b>，而不是等到采集端被撑爆才发现。</para>
/// <para><b>命名分三族</b>（用户指定）：<c>node_*</c> = 被管主机（node_exporter 原名）、
/// <c>container_*</c> = 容器（cAdvisor 原名）、<c>whalefleet_node_*</c> = 平台自身。
/// 三族之外的名字一律不允许。</para>
/// <para><b>唯一的「模式名」</b>：<c>node_memory_&lt;Key&gt;</c>（node_exporter 的 meminfo collector
/// 也是逐键出指标，键名随内核版本增减）⇒ 它只能按<b>前缀模式</b>登记，不能按固定名字登记。</para>
/// </remarks>
public static class MetricNames
{
    /// <summary>
    /// 平台自身：HTTP 请求总数。
    /// </summary>
    public const string HttpRequestsTotal = "whalefleet_node_http_requests_total";

    /// <summary>
    /// 平台自身：HTTP 请求耗时分布。
    /// </summary>
    public const string HttpRequestDurationSeconds = "whalefleet_node_http_request_duration_seconds";

    /// <summary>
    /// 平台自身：Docker 调用总数。
    /// </summary>
    public const string DockerCallsTotal = "whalefleet_node_docker_calls_total";

    /// <summary>
    /// 平台自身：Docker 调用失败总数。
    /// </summary>
    public const string DockerCallFailuresTotal = "whalefleet_node_docker_call_failures_total";

    /// <summary>
    /// 平台自身：Docker 调用耗时分布。
    /// </summary>
    public const string DockerCallDurationSeconds = "whalefleet_node_docker_call_duration_seconds";

    /// <summary>
    /// 平台自身：数据库查询耗时分布。
    /// </summary>
    public const string DbQueryDurationSeconds = "whalefleet_node_db_query_duration_seconds";

    /// <summary>
    /// 平台自身：Docker 客户端池水位。
    /// </summary>
    public const string DockerClientsPoolSize = "whalefleet_node_docker_clients_pool_size";

    /// <summary>
    /// 被管主机：每核 CPU 累计秒（node_exporter 原名）。
    /// </summary>
    public const string NodeCpuSecondsTotal = "node_cpu_seconds_total";

    /// <summary>
    /// 被管主机：每核 guest CPU 累计秒（node_exporter 原名）。
    /// </summary>
    public const string NodeCpuGuestSecondsTotal = "node_cpu_guest_seconds_total";

    /// <summary>
    /// 被管主机：1 分钟负载（node_exporter 原名）。
    /// </summary>
    public const string NodeLoad1 = "node_load1";

    /// <summary>
    /// 被管主机：5 分钟负载（node_exporter 原名）。
    /// </summary>
    public const string NodeLoad5 = "node_load5";

    /// <summary>
    /// 被管主机：15 分钟负载（node_exporter 原名）。
    /// </summary>
    public const string NodeLoad15 = "node_load15";

    /// <summary>
    /// 被管主机：开机时刻（node_exporter 原名）。
    /// </summary>
    public const string NodeBootTimeSeconds = "node_boot_time_seconds";

    /// <summary>
    /// 被管主机：采样时刻（node_exporter 原名）。
    /// </summary>
    public const string NodeTimeSeconds = "node_time_seconds";

    /// <summary>
    /// 被管主机：内存字段的<b>前缀模式</b>（<c>node_memory_</c>）。
    /// </summary>
    public const string NodeMemoryPrefix = "node_memory_";

    /// <summary>
    /// 被管主机：内存字段带单位时的后缀（<c>_bytes</c>）。
    /// </summary>
    public const string NodeMemoryBytesSuffix = "_bytes";

    /// <summary>
    /// 被管主机：文件系统总容量（node_exporter 原名）。
    /// </summary>
    public const string NodeFilesystemSizeBytes = "node_filesystem_size_bytes";

    /// <summary>
    /// 被管主机：文件系统<b>非特权用户可用</b>空间（node_exporter 原名）。
    /// </summary>
    public const string NodeFilesystemAvailBytes = "node_filesystem_avail_bytes";

    /// <summary>
    /// 被管主机：网卡累计接收字节（node_exporter 原名）。
    /// </summary>
    public const string NodeNetworkReceiveBytesTotal = "node_network_receive_bytes_total";

    /// <summary>
    /// 被管主机：网卡累计发送字节（node_exporter 原名）。
    /// </summary>
    public const string NodeNetworkTransmitBytesTotal = "node_network_transmit_bytes_total";

    /// <summary>
    /// 容器：CPU 累计秒（cAdvisor 原名，带 <c>cpu</c> 标签）。
    /// </summary>
    public const string ContainerCpuUsageSecondsTotal = "container_cpu_usage_seconds_total";

    /// <summary>
    /// 容器：内存总用量（cAdvisor 原名）。
    /// </summary>
    public const string ContainerMemoryUsageBytes = "container_memory_usage_bytes";

    /// <summary>
    /// 容器：内存工作集（cAdvisor 原名）。
    /// </summary>
    public const string ContainerMemoryWorkingSetBytes = "container_memory_working_set_bytes";

    /// <summary>
    /// 容器：内存上限（cAdvisor 原名）。
    /// </summary>
    public const string ContainerSpecMemoryLimitBytes = "container_spec_memory_limit_bytes";

    /// <summary>
    /// 容器：网络累计接收字节（cAdvisor 原名）。
    /// </summary>
    public const string ContainerNetworkReceiveBytesTotal = "container_network_receive_bytes_total";

    /// <summary>
    /// 容器：网络累计发送字节（cAdvisor 原名）。
    /// </summary>
    public const string ContainerNetworkTransmitBytesTotal = "container_network_transmit_bytes_total";

    /// <summary>
    /// 容器：创建时刻（cAdvisor 原名；值取<b>创建时间</b>，不是启动时间）。
    /// </summary>
    public const string ContainerStartTimeSeconds = "container_start_time_seconds";

    /// <summary>
    /// 标签名：HTTP 方法。
    /// </summary>
    public const string LabelMethod = "method";

    /// <summary>
    /// 标签名：路由模板（<b>不是</b>原始路径）。
    /// </summary>
    public const string LabelRoute = "route";

    /// <summary>
    /// 标签名：响应状态码。
    /// </summary>
    public const string LabelStatus = "status";

    /// <summary>
    /// 标签名：主机名（<c>hosts.name</c>）。
    /// </summary>
    public const string LabelHost = "host";

    /// <summary>
    /// 标签名：数据库操作名。
    /// </summary>
    public const string LabelOperation = "operation";

    /// <summary>
    /// 标签名：CPU 序号（被管主机是每核序号；容器恒为 <c>total</c>）。
    /// </summary>
    public const string LabelCpu = "cpu";

    /// <summary>
    /// 标签名：CPU 模式（<c>user</c> / <c>nice</c> / …）。
    /// </summary>
    public const string LabelMode = "mode";

    /// <summary>
    /// 标签名：设备名（文件系统路径或网卡名）。
    /// </summary>
    /// <remarks>
    /// <b>为什么不用「路径」这种高基数的名字</b>：<c>device</c> 是 node_exporter 的原名，
    /// 现有 node_exporter 抓取配置（Grafana 面板、告警规则）能直接复用；
    /// 而标签值的基数由「一台主机上被采集的网卡与文件系统个数」决定，是有界的。
    /// </remarks>
    public const string LabelDevice = "device";

    /// <summary>
    /// 标签名：容器名。
    /// </summary>
    public const string LabelName = "name";

    /// <summary>
    /// 标签名：容器镜像名。
    /// </summary>
    public const string LabelImage = "image";

    /// <summary>
    /// 命名空间：被管主机（node_exporter）。
    /// </summary>
    public const string NamespaceNode = "node_";

    /// <summary>
    /// 命名空间：容器（cAdvisor）。
    /// </summary>
    public const string NamespaceContainer = "container_";

    /// <summary>
    /// 命名空间：平台自身。
    /// </summary>
    public const string NamespacePlatform = "whalefleet_node_";

    /// <summary>
    /// 路由模板在「没有匹配到端点」时的固定取值。
    /// </summary>
    /// <remarks>
    /// <b>绝不能用原始路径</b>：那会让每个不存在的 URL 都变成一条新序列，采集端会被撑爆。
    /// </remarks>
    public const string UnmatchedRoute = "unmatched";

    private static readonly Dictionary<string, MetricDefinition> _definitions =
        new(StringComparer.Ordinal)
        {
            [HttpRequestsTotal] = new(
                HttpRequestsTotal,
                MetricType.Counter,
                [LabelMethod, LabelRoute, LabelStatus],
                "Total number of HTTP requests processed by this Whalefleet instance."),
            [HttpRequestDurationSeconds] = new(
                HttpRequestDurationSeconds,
                MetricType.Histogram,
                [LabelMethod, LabelRoute],
                "Duration of HTTP requests handled by this Whalefleet instance in seconds."),
            [DockerCallsTotal] = new(
                DockerCallsTotal,
                MetricType.Counter,
                [],
                "Total number of Docker API calls issued by this Whalefleet instance."),
            [DockerCallFailuresTotal] = new(
                DockerCallFailuresTotal,
                MetricType.Counter,
                [],
                "Total number of failed Docker API calls issued by this Whalefleet instance."),
            [DockerCallDurationSeconds] = new(
                DockerCallDurationSeconds,
                MetricType.Histogram,
                [],
                "Duration of Docker API calls issued by this Whalefleet instance in seconds."),
            [DbQueryDurationSeconds] = new(
                DbQueryDurationSeconds,
                MetricType.Histogram,
                [LabelOperation],
                "Duration of database queries executed by this Whalefleet instance in seconds."),
            [DockerClientsPoolSize] = new(
                DockerClientsPoolSize,
                MetricType.Gauge,
                [],
                "Number of Docker clients currently held by the client pool."),

            [NodeCpuSecondsTotal] = new(
                NodeCpuSecondsTotal,
                MetricType.Counter,
                [LabelHost, LabelCpu, LabelMode],
                "Seconds the CPUs spent in each mode (node_exporter compatible)."),
            [NodeCpuGuestSecondsTotal] = new(
                NodeCpuGuestSecondsTotal,
                MetricType.Counter,
                [LabelHost, LabelCpu, LabelMode],
                "Seconds the CPUs spent in guests, per mode (node_exporter compatible)."),
            [NodeLoad1] = new(
                NodeLoad1,
                MetricType.Gauge,
                [LabelHost],
                "1m load average."),
            [NodeLoad5] = new(
                NodeLoad5,
                MetricType.Gauge,
                [LabelHost],
                "5m load average."),
            [NodeLoad15] = new(
                NodeLoad15,
                MetricType.Gauge,
                [LabelHost],
                "15m load average."),
            [NodeBootTimeSeconds] = new(
                NodeBootTimeSeconds,
                MetricType.Gauge,
                [LabelHost],
                "Node boot time, in unixtime."),
            [NodeTimeSeconds] = new(
                NodeTimeSeconds,
                MetricType.Gauge,
                [LabelHost],
                "System time in seconds since epoch (1970)."),

            [NodeFilesystemSizeBytes] = new(
                NodeFilesystemSizeBytes,
                MetricType.Gauge,
                [LabelHost, LabelDevice],
                "Filesystem size in bytes."),
            [NodeFilesystemAvailBytes] = new(
                NodeFilesystemAvailBytes,
                MetricType.Gauge,
                [LabelHost, LabelDevice],
                "Filesystem space available to non-privileged users in bytes."),
            [NodeNetworkReceiveBytesTotal] = new(
                NodeNetworkReceiveBytesTotal,
                MetricType.Counter,
                [LabelHost, LabelDevice],
                "Cumulative count of bytes received."),
            [NodeNetworkTransmitBytesTotal] = new(
                NodeNetworkTransmitBytesTotal,
                MetricType.Counter,
                [LabelHost, LabelDevice],
                "Cumulative count of bytes sent."),

            [ContainerCpuUsageSecondsTotal] = new(
                ContainerCpuUsageSecondsTotal,
                MetricType.Counter,
                [LabelHost, LabelName, LabelImage, LabelCpu],
                "Cumulative cpu time consumed in seconds (cAdvisor compatible)."),
            [ContainerMemoryUsageBytes] = new(
                ContainerMemoryUsageBytes,
                MetricType.Gauge,
                [LabelHost, LabelName, LabelImage],
                "Current memory usage in bytes, including all memory regardless of when it was accessed."),
            [ContainerMemoryWorkingSetBytes] = new(
                ContainerMemoryWorkingSetBytes,
                MetricType.Gauge,
                [LabelHost, LabelName, LabelImage],
                "Current working set in bytes."),
            [ContainerSpecMemoryLimitBytes] = new(
                ContainerSpecMemoryLimitBytes,
                MetricType.Gauge,
                [LabelHost, LabelName, LabelImage],
                "Memory limit for the container."),
            [ContainerNetworkReceiveBytesTotal] = new(
                ContainerNetworkReceiveBytesTotal,
                MetricType.Counter,
                [LabelHost, LabelName, LabelImage],
                "Cumulative count of bytes received."),
            [ContainerNetworkTransmitBytesTotal] = new(
                ContainerNetworkTransmitBytesTotal,
                MetricType.Counter,
                [LabelHost, LabelName, LabelImage],
                "Cumulative count of bytes sent."),
            [ContainerStartTimeSeconds] = new(
                ContainerStartTimeSeconds,
                MetricType.Gauge,
                [LabelHost, LabelName, LabelImage],
                "Start time of the container since unix epoch in seconds."),
        };

    /// <summary>
    /// 全部<b>固定名</b>指标的登记项。
    /// </summary>
    public static IReadOnlyCollection<MetricDefinition> All => _definitions.Values;

    /// <summary>
    /// 指标名是否已登记（固定名，或符合 <c>node_memory_</c> 前缀模式）。
    /// </summary>
    /// <param name="name">指标名。</param>
    /// <returns>已登记返回 <see langword="true"/>。</returns>
    public static bool IsKnownName(string name) => TryResolve(name, out _);

    /// <summary>
    /// 解析指标登记项。
    /// </summary>
    /// <param name="name">指标名。</param>
    /// <param name="definition">解析出的登记项。</param>
    /// <returns>解析成功返回 <see langword="true"/>；未登记返回 <see langword="false"/>。</returns>
    public static bool TryResolve(string name, out MetricDefinition definition)
    {
        if (name is null)
        {
            definition = null!;
            return false;
        }

        if (_definitions.TryGetValue(name, out MetricDefinition? fixedDefinition))
        {
            definition = fixedDefinition;
            return true;
        }

        if (TryResolveNodeMemoryKey(name, out string? key))
        {
            definition = new MetricDefinition(
                name,
                MetricType.Gauge,
                [LabelHost],
                $"Memory information field {key}.");
            return true;
        }

        definition = null!;
        return false;
    }

    /// <summary>
    /// 解析指标登记项；未登记则抛异常。
    /// </summary>
    /// <param name="name">指标名。</param>
    /// <returns>登记项。</returns>
    /// <exception cref="ArgumentException">指标名未登记。</exception>
    public static MetricDefinition Resolve(string name)
    {
        if (!TryResolve(name, out MetricDefinition definition))
        {
            throw new ArgumentException($"指标 {name} 未在指标表中登记。", nameof(name));
        }

        return definition;
    }

    /// <summary>
    /// 校验标签集是否符合该指标的登记项。
    /// </summary>
    /// <param name="name">指标名。</param>
    /// <param name="labels">标签集。</param>
    /// <exception cref="ArgumentException">指标名未登记、标签名未登记、或该标签名不被该指标允许。</exception>
    public static void ValidateLabels(string name, MetricLabels labels)
    {
        ArgumentNullException.ThrowIfNull(labels);

        MetricDefinition definition = Resolve(name);

        foreach (string labelName in labels.Names)
        {
            bool allowed = false;

            foreach (string candidate in definition.AllowedLabelNames)
            {
                if (String.Equals(candidate, labelName, StringComparison.Ordinal))
                {
                    allowed = true;
                    break;
                }
            }

            if (!allowed)
            {
                throw new ArgumentException(
                    $"指标 {name} 不允许标签 {labelName}（允许的标签：{String.Join(", ", definition.AllowedLabelNames)}）。",
                    nameof(labels));
            }
        }

        foreach (string labelValue in labels.Values)
        {
            if (labelValue.Length == 0)
            {
                throw new ArgumentException($"指标 {name} 的标签值不能为空串。", nameof(labels));
            }
        }
    }

    /// <summary>
    /// 指标名是否落在三族命名空间之内。
    /// </summary>
    /// <param name="name">指标名。</param>
    /// <returns>落在三族之内返回 <see langword="true"/>。</returns>
    public static bool IsInKnownNamespace(string name)
    {
        if (name is null)
        {
            return false;
        }

        return name.StartsWith(NamespaceNode, StringComparison.Ordinal)
            || name.StartsWith(NamespaceContainer, StringComparison.Ordinal)
            || name.StartsWith(NamespacePlatform, StringComparison.Ordinal);
    }

    /// <summary>
    /// 解析 <c>node_memory_&lt;Key&gt;</c> 形式的内存字段名。
    /// </summary>
    /// <remarks>
    /// 规则与 node_exporter 的 meminfo collector 对齐：
    /// <b>带单位</b>的键加 <c>_bytes</c> 后缀，<b>无单位</b>的计数键<b>不加</b>。
    /// 这里只做形态校验（键名非空且首字符为字母），具体带不带后缀由采集端按单位决定。
    /// </remarks>
    /// <param name="name">指标名。</param>
    /// <param name="key">解析出的键名。</param>
    /// <returns>符合形态返回 <see langword="true"/>。</returns>
    public static bool TryResolveNodeMemoryKey(string name, out string? key)
    {
        key = null;

        if (!name.StartsWith(NodeMemoryPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        string remainder = name[NodeMemoryPrefix.Length..];

        if (remainder.EndsWith(NodeMemoryBytesSuffix, StringComparison.Ordinal))
        {
            remainder = remainder[..^NodeMemoryBytesSuffix.Length];
        }

        if (!IsValidMemoryKey(remainder))
        {
            return false;
        }

        key = remainder;
        return true;
    }

    private static bool IsValidMemoryKey(string key)
    {
        if (key.Length == 0)
        {
            return false;
        }

        if (!Char.IsAsciiLetter(key[0]))
        {
            return false;
        }

        for (int i = 1; i < key.Length; i++)
        {
            char c = key[i];

            if (!Char.IsAsciiLetterOrDigit(c) && c != '_')
            {
                return false;
            }
        }

        return true;
    }
}
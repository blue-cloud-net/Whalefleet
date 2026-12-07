using System.Collections.Concurrent;

using Whalefleet.Agent.Transport;
using Whalefleet.Application.Abstractions.Metrics;

namespace Whalefleet.Infrastructure.Agents;

/// <summary>
/// 宿主机指标的进程内存储：保留「最近一次采样 + 最近 60 次」，
/// 并把每次采样写进指标仓储（供 <c>/metrics</c> 渲染）。
/// </summary>
/// <remarks>
/// <para><b>为什么放在 Infrastructure</b>：它要同时写指标仓储（Infrastructure 的实现）
/// 与持有传输契约（Agent.Transport），而 Application 层两者都不该看见。</para>
/// <para><b>为什么按主机名索引</b>：接口层的 <c>hostId</c> 就是主机名，
/// 按它索引可以免掉「名字 → 主键」的一次解析。</para>
/// <para><b>改名怎么办</b>：改名后新名字产生新条目，旧名字的条目不再被更新，
/// 静默超过阈值后由 <see cref="Prune"/> 连同它的序列一起清掉——
/// 面板上最多短暂出现两台同名不同名的机器，随后自动收敛。</para>
/// <para><b>主机标签用主机名</b>：与容器指标的 <c>host</c> 标签同源
/// （都是 <c>hosts.name</c>），这样 Prometheus 里能按主机名把两族指标关联起来。</para>
/// </remarks>
public sealed class HostMetricsStore(IMetricsRegistry registry, TimeProvider time) : IHostMetricsStore
{
    /// <summary>环形缓冲保留的采样点数。</summary>
    public const int HistoryLimit = 60;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>
    /// 记录一次采样（Agent 上报或平台拉取）。
    /// </summary>
    /// <param name="hostName">主机名（<c>host</c> 标签的值）。</param>
    /// <param name="sample">采样（Agent 传输契约）。</param>
    /// <exception cref="ArgumentException"><paramref name="hostName"/> 为空。</exception>
    /// <exception cref="ArgumentNullException"><paramref name="sample"/> 为 <see langword="null"/>。</exception>
    public void Record(string hostName, HostMetricsSample sample)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostName);
        ArgumentNullException.ThrowIfNull(sample);

        HostMetricsSnapshot snapshot = Project(sample);

        Entry entry = this._entries.GetOrAdd(hostName, static _ => new Entry());
        entry.Push(snapshot, time.GetUtcNow());

        this.Write(hostName, snapshot, entry);
    }

    /// <inheritdoc />
    public HostMetricsSnapshot? Latest(string hostName) =>
        string.IsNullOrWhiteSpace(hostName)
            ? null
            : this._entries.TryGetValue(hostName, out Entry? entry) ? entry.Latest : null;

    /// <inheritdoc />
    public HostMetricsSnapshot[] History(string hostName) =>
        string.IsNullOrWhiteSpace(hostName)
            ? []
            : this._entries.TryGetValue(hostName, out Entry? entry) ? entry.History() : [];

    /// <inheritdoc />
    public DateTimeOffset? LastSeen(string hostName) =>
        string.IsNullOrWhiteSpace(hostName)
            ? null
            : this._entries.TryGetValue(hostName, out Entry? entry) ? entry.LastSeen : null;

    /// <summary>
    /// 清理长时间没有上报的主机，并从指标仓储里移除它们的序列。
    /// </summary>
    /// <param name="maxAge">允许的最长静默时长。</param>
    /// <returns>被清理掉的主机名。</returns>
    /// <remarks>
    /// <b>为什么必须清理</b>：Prometheus 靠「序列消失」判断目标已下线。
    /// 主机不再上报却留着旧序列，面板上就会一直显示一台已经关机的机器。
    /// </remarks>
    public IReadOnlyList<string> Prune(TimeSpan maxAge)
    {
        var removed = new List<string>();
        DateTimeOffset now = time.GetUtcNow();

        foreach (string hostName in this._entries.Keys)
        {
            if (!this._entries.TryGetValue(hostName, out Entry? entry) || now - entry.LastSeen < maxAge)
            {
                continue;
            }

            if (!this._entries.TryRemove(hostName, out Entry? removedEntry))
            {
                continue;
            }

            foreach ((string name, MetricLabels labels) in removedEntry.Series)
            {
                registry.RemoveSeries(name, labels);
            }

            removed.Add(hostName);
        }

        return removed;
    }

    /// <summary>
    /// 把 Agent 的传输结构投影成对外结构。
    /// </summary>
    /// <param name="sample">采样。</param>
    /// <returns>投影。</returns>
    private static HostMetricsSnapshot Project(HostMetricsSample sample)
    {
        var cpu = new List<HostCpuSnapshot>(sample.Cpu.Count);

        foreach (CpuTimeSample item in sample.Cpu)
        {
            cpu.Add(new HostCpuSnapshot(item.Cpu, item.Mode, item.Seconds, item.Guest));
        }

        var memory = new List<HostMemorySnapshot>(sample.Memory.Count);

        foreach (MemorySample item in sample.Memory)
        {
            memory.Add(new HostMemorySnapshot(item.Key, item.Value));
        }

        return new HostMetricsSnapshot(
            sample.Load1,
            sample.Load5,
            sample.Load15,
            sample.BootTimeSeconds,
            sample.TimeSeconds,
            cpu,
            memory);
    }

    /// <summary>
    /// 把一次采样写进指标仓储。
    /// </summary>
    /// <param name="hostName">主机名。</param>
    /// <param name="snapshot">采样投影。</param>
    /// <param name="entry">条目。</param>
    /// <remarks>
    /// <para><b>这里绝不能抛异常</b>：调用链的终点是心跳循环——
    /// 一旦异常逃出去，直连连接会被拆掉，<b>所有存量 Agent 一起下线</b>。
    /// 而抛出的最可能原因恰恰是采集来的数据本身不规整
    /// （某个内核的 <c>/proc/meminfo</c> 键名不符合指标命名规则）。</para>
    /// <para><b>双保险</b>：未登记的指标名先被跳过，剩下的写入再整体兜一层 try/catch。</para>
    /// </remarks>
    private void Write(string hostName, HostMetricsSnapshot snapshot, Entry entry)
    {
        var series = new List<(string Name, MetricLabels Labels)>();

        try
        {
            foreach (HostCpuSnapshot cpu in snapshot.Cpu)
            {
                string name = cpu.Guest ? MetricNames.NodeCpuGuestSecondsTotal : MetricNames.NodeCpuSecondsTotal;
                MetricLabels labels = MetricLabels.Create(
                    (MetricNames.LabelHost, hostName),
                    (MetricNames.LabelCpu, cpu.Cpu),
                    (MetricNames.LabelMode, cpu.Mode));

                // CPU 是**累计量**：必须覆盖写绝对值，不能用累加——
                // 累加会把「本次累计 3600 秒」写成「3600、7200、10800…」。
                registry.SetCounterAbsolute(name, labels, cpu.Seconds);
                series.Add((name, labels));
            }

            MetricLabels hostLabels = MetricLabels.Create((MetricNames.LabelHost, hostName));

            this.SetGauge(MetricNames.NodeLoad1, hostLabels, snapshot.Load1, series);
            this.SetGauge(MetricNames.NodeLoad5, hostLabels, snapshot.Load5, series);
            this.SetGauge(MetricNames.NodeLoad15, hostLabels, snapshot.Load15, series);
            this.SetGauge(MetricNames.NodeBootTimeSeconds, hostLabels, snapshot.BootTimeSeconds, series);
            this.SetGauge(MetricNames.NodeTimeSeconds, hostLabels, snapshot.TimeSeconds, series);

            foreach (HostMemorySnapshot memory in snapshot.Memory)
            {
                this.SetGauge(MetricNames.NodeMemoryPrefix + memory.Key, hostLabels, memory.Value, series);
            }
        }
        catch (Exception)
        {
            // 指标是旁路：写不进去也不能影响采集通道。
        }

        entry.ReplaceSeries(series);
    }

    private void SetGauge(
        string name, MetricLabels labels, double value, List<(string Name, MetricLabels Labels)> series)
    {
        // 未登记的指标名直接跳过：/proc/meminfo 的键名由内核决定，
        // 某个内核多出一个不合规的键，不该让整台主机的指标全丢。
        if (!MetricNames.IsKnownName(name))
        {
            return;
        }

        registry.SetGauge(name, labels, value);
        series.Add((name, labels));
    }

    private sealed class Entry
    {
        private readonly Lock _gate = new();
        private readonly Queue<HostMetricsSnapshot> _history = new();
        private List<(string Name, MetricLabels Labels)> _series = [];

        public HostMetricsSnapshot? Latest { get; private set; }

        public DateTimeOffset LastSeen { get; private set; }

        public void Push(HostMetricsSnapshot snapshot, DateTimeOffset now)
        {
            lock (this._gate)
            {
                this.Latest = snapshot;
                this.LastSeen = now;
                this._history.Enqueue(snapshot);

                while (this._history.Count > HistoryLimit)
                {
                    this._history.Dequeue();
                }
            }
        }

        public HostMetricsSnapshot[] History()
        {
            lock (this._gate)
            {
                return this._history.ToArray();
            }
        }

        /// <summary>本主机已写入指标仓储的序列（清理时按它们逐条删除）。</summary>
        public IReadOnlyList<(string Name, MetricLabels Labels)> Series
        {
            get
            {
                lock (this._gate)
                {
                    return this._series;
                }
            }
        }

        public void ReplaceSeries(List<(string Name, MetricLabels Labels)> series)
        {
            lock (this._gate)
            {
                this._series = series;
            }
        }
    }
}
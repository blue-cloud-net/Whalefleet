using System.Globalization;
using System.Text;

namespace Whalefleet.Agent.Transport;

/// <summary>
/// <c>/proc</c> 文件的<b>纯解析</b>函数：只吃文本、只出结构，不碰任何 IO。
/// </summary>
/// <remarks>
/// <para><b>为什么独立成纯函数</b>：Agent 跑在远端机器上，本地测不到它的 <c>/proc</c>；
/// 而解析规则（尤其 node_exporter 的键名与单位约定）恰恰是最容易写错、又最难靠肉眼发现的部分。
/// 拆成纯函数后，单测可以在任意机器上直接喂真实的 <c>/proc</c> 文本。</para>
/// <para><b>口径对齐 node_exporter</b>：CPU 累计秒、负载、启动时间、内存字段全部按
/// node_exporter 的规则产出，Prometheus 侧可直接复用现成的 node_exporter 面板。</para>
/// </remarks>
public static class ProcMetricsParser
{
    /// <summary>
    /// 内核时钟节拍数（USER_HZ）。Linux 上几乎恒为 100。
    /// </summary>
    public const double DefaultClockTicks = 100.0;

    /// <summary>
    /// CPU 累计时间的 mode 顺序（对应 <c>/proc/stat</c> 里 user…steal 的字段顺序）。
    /// </summary>
    private static readonly string[] _cpuModes =
        ["user", "nice", "system", "idle", "iowait", "irq", "softirq", "steal"];

    /// <summary>
    /// 解析 <c>/proc/stat</c> 的 CPU 累计时间。
    /// </summary>
    /// <param name="statText"><c>/proc/stat</c> 全文。</param>
    /// <param name="clockTicks">内核时钟节拍数；非正值时退回 <see cref="DefaultClockTicks"/>。</param>
    /// <returns>各 CPU 核、各 mode 的累计秒数。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="statText"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para><b>与 node_exporter 的两处一致口径</b>：</para>
    /// <list type="number">
    /// <item><b>聚合行被跳过</b>：<c>cpu 12345 …</c> 那一行是全机合计，
    /// node_exporter 只导出<b>每核</b>的 <c>node_cpu_seconds_total{cpu="N"}</c>。</item>
    /// <item><b>虚拟机时间单独一族，且不从 user/nice 里扣除</b>：内核把 guest 时间
    /// 也记在 user 里、guest_nice 记在 nice 里——<c>/proc/stat</c> 的 user 字段本来就是
    /// 「含 guest」的口径。node_exporter 正是这么处理的（其源码注释：
    /// "Guest CPU is also accounted for in cpuStat.User and cpuStat.Nice"）——
    /// 它把 guest 另出一族 <c>node_cpu_guest_seconds_total</c>，而
    /// <c>node_cpu_seconds_total</c> 直接用<b>原始</b> user / nice，不做扣减。</item>
    /// </list>
    /// </remarks>
    public static IReadOnlyList<CpuTimeSample> ParseCpuTimes(
        string statText, double clockTicks = DefaultClockTicks)
    {
        ArgumentNullException.ThrowIfNull(statText);

        double ticks = clockTicks > 0 ? clockTicks : DefaultClockTicks;
        var samples = new List<CpuTimeSample>();

        foreach (string rawLine in statText.Split('\n'))
        {
            string line = rawLine.Trim();

            if (line.Length == 0)
            {
                continue;
            }

            if (!line.StartsWith("cpu", StringComparison.Ordinal))
            {
                // cpu 行是连续的；后面是 intr / ctxt / btime 等别的行。
                break;
            }

            string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            if (fields.Length < 9)
            {
                continue;
            }

            string cpu = fields[0]["cpu".Length..];

            if (cpu.Length == 0 || !cpu.All(Char.IsAsciiDigit))
            {
                // 聚合行（"cpu" 后面没有编号）在这里被排除。
                continue;
            }

            var values = new double[fields.Length - 1];
            bool parsed = true;

            for (int i = 0; i < values.Length; i++)
            {
                if (!Double.TryParse(fields[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
                {
                    parsed = false;
                    break;
                }
            }

            if (!parsed)
            {
                continue;
            }

            double guest = values.Length > 8 ? values[8] : 0;
            double guestNice = values.Length > 9 ? values[9] : 0;

            // ⚠️ **不扣减 guest**：内核的 guest 记账有 ±1 tick 抖动（实测同一台机器
            // 60 秒内回退 146 次），扣减出来的 user−guest **不是单调累计量**，
            // 下游会把它当成「计数器重置」⇒ CPU 曲线断成几段。
            // node_exporter 也不扣——它直接用原始 user / nice，并把 guest 另出一族。
            double[] modeValues =
                [values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7]];

            for (int i = 0; i < _cpuModes.Length; i++)
            {
                samples.Add(new CpuTimeSample(cpu, _cpuModes[i], modeValues[i] / ticks));
            }

            samples.Add(new CpuTimeSample(cpu, "user", guest / ticks, Guest: true));
            samples.Add(new CpuTimeSample(cpu, "nice", guestNice / ticks, Guest: true));
        }

        return samples;
    }

    /// <summary>
    /// 解析 <c>/proc/stat</c> 里的启动时间（<c>btime</c> 行）。
    /// </summary>
    /// <param name="statText"><c>/proc/stat</c> 全文。</param>
    /// <returns>启动时间（Unix 秒）；找不到时返回 0。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="statText"/> 为 <see langword="null"/>。</exception>
    public static long ParseBootTimeSeconds(string statText)
    {
        ArgumentNullException.ThrowIfNull(statText);

        foreach (string rawLine in statText.Split('\n'))
        {
            string line = rawLine.Trim();

            if (!line.StartsWith("btime", StringComparison.Ordinal))
            {
                continue;
            }

            string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            if (fields.Length >= 2
                && Int64.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long bootTime))
            {
                return bootTime;
            }
        }

        return 0;
    }

    /// <summary>
    /// 解析 <c>/proc/meminfo</c>。
    /// </summary>
    /// <param name="meminfoText"><c>/proc/meminfo</c> 全文。</param>
    /// <returns>各内存字段（键名已按 node_exporter 口径规范化）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="meminfoText"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para><b>两条规则，与 node_exporter 的 meminfo collector 一致</b>：</para>
    /// <list type="number">
    /// <item><b>带单位（kB）的键换算成字节并加 <c>_bytes</c> 后缀</b>
    /// （<c>MemTotal</c> → <c>MemTotal_bytes</c>）。</item>
    /// <item><b>无单位的计数键原样保留</b>（<c>HugePages_Total</c> <b>不加</b>后缀）。</item>
    /// </list>
    /// <para><b>括号键要规范化</b>：<c>/proc/meminfo</c> 里有 <c>Active(anon)</c> 这类键，
    /// 直接当指标名是非法的。node_exporter 的口径是左括号变下划线、右括号去掉
    /// （<c>Active(anon)</c> → <c>Active_anon</c>）。</para>
    /// </remarks>
    public static IReadOnlyList<MemorySample> ParseMeminfo(string meminfoText)
    {
        ArgumentNullException.ThrowIfNull(meminfoText);

        var samples = new List<MemorySample>();

        foreach (string rawLine in meminfoText.Split('\n'))
        {
            string line = rawLine.Trim();

            if (line.Length == 0)
            {
                continue;
            }

            int separator = line.IndexOf(':', StringComparison.Ordinal);

            if (separator <= 0)
            {
                continue;
            }

            string key = SanitizeMemoryKey(line[..separator].Trim());
            string[] parts = line[(separator + 1)..]
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            if (key.Length == 0 || parts.Length == 0)
            {
                continue;
            }

            if (!Double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                continue;
            }

            if (parts.Length > 1)
            {
                if (!String.Equals(parts[1], "kB", StringComparison.Ordinal))
                {
                    // 未知单位：宁可不报，也不要报一个错的字节数。
                    continue;
                }

                value *= 1024;
                key += "_bytes";
            }

            samples.Add(new MemorySample(key, value));
        }

        return samples;
    }

    /// <summary>
    /// 解析 <c>/proc/loadavg</c> 的三个平均负载。
    /// </summary>
    /// <param name="loadavgText"><c>/proc/loadavg</c> 全文。</param>
    /// <param name="load1">1 分钟平均负载。</param>
    /// <param name="load5">5 分钟平均负载。</param>
    /// <param name="load15">15 分钟平均负载。</param>
    /// <returns>解析成功返回 <see langword="true"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="loadavgText"/> 为 <see langword="null"/>。</exception>
    public static bool TryParseLoadAverage(
        string loadavgText, out double load1, out double load5, out double load15)
    {
        ArgumentNullException.ThrowIfNull(loadavgText);

        load1 = 0;
        load5 = 0;
        load15 = 0;

        string[] fields = loadavgText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        if (fields.Length < 3)
        {
            return false;
        }

        return Double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out load1)
            && Double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out load5)
            && Double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out load15);
    }

    /// <summary>
    /// 规范化内存字段名：左括号变下划线、右括号去掉。
    /// </summary>
    /// <param name="key">原始键名。</param>
    /// <returns>规范化后的键名。</returns>
    private static string SanitizeMemoryKey(string key)
    {
        var builder = new StringBuilder(key.Length);

        foreach (char c in key)
        {
            if (c == '(')
            {
                builder.Append('_');
            }
            else if (c != ')')
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 解析 <c>/proc/net/dev</c>：各网卡的累计收发字节。
    /// </summary>
    /// <param name="netDevText"><c>/proc/net/dev</c> 全文。</param>
    /// <returns>各网卡的累计收发字节（按文件顺序）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="netDevText"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para><b>格式</b>：两行表头之后每行一个接口，形如
    /// <c>  eth0: 123456 789 0 0 0 0 0 0  654321 789 0 0 0 0 0 0</c>——
    /// 冒号前是接口名，冒号后依次是接收侧的 8 个计数与发送侧的 8 个计数，
    /// 其中<b>第 1 个是字节数</b>，其余是包数与错误数。</para>
    /// <para><b>为什么给累计量而不是速率</b>：速率要由相邻两份样本相减，
    /// 而「同来源、同接口集合」这个前提只有采集端知道 ⇒ 这里只报累计量。</para>
    /// </remarks>
    public static IReadOnlyList<NetworkInterfaceSample> ParseNetDev(string netDevText)
    {
        ArgumentNullException.ThrowIfNull(netDevText);

        var samples = new List<NetworkInterfaceSample>();

        foreach (string rawLine in netDevText.Split('\n'))
        {
            string line = rawLine.Trim();

            if (line.Length == 0)
            {
                continue;
            }

            int separator = line.IndexOf(':', StringComparison.Ordinal);

            // 两行表头没有冒号 ⇒ 天然被跳过。
            if (separator <= 0)
            {
                continue;
            }

            string name = line[..separator].Trim();
            if (name.Length == 0)
            {
                continue;
            }

            string[] fields = line[(separator + 1)..]
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            // 接收 8 列 + 发送 8 列；少一列就说明格式不认识，宁可不报。
            if (fields.Length < 16)
            {
                continue;
            }

            if (!Double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double rx)
                || !Double.TryParse(fields[8], NumberStyles.Float, CultureInfo.InvariantCulture, out double tx))
            {
                continue;
            }

            samples.Add(new NetworkInterfaceSample(name, rx, tx));
        }

        return samples;
    }

    /// <summary>
    /// 从解析结果里挑出参与聚合的网卡。
    /// </summary>
    /// <param name="all"><see cref="ParseNetDev"/> 的结果。</param>
    /// <param name="wanted">
    /// 显式指定的接口名；为空时按「排除回环与虚拟接口」处理。
    /// </param>
    /// <param name="missing">指定了但不存在的接口名。</param>
    /// <returns>参与聚合的网卡（保持文件顺序）。</returns>
    /// <remarks>
    /// <para><b>默认排除哪些接口</b>：回环 <c>lo</c>，
    /// 以及 Docker / CNI / bond 成员等虚拟接口前缀
    /// （<c>docker</c>、<c>veth</c>、<c>br-</c>、<c>virbr</c>、<c>cni</c>、<c>flannel</c>、<c>tunl</c>、<c>kube</c>）。
    /// 它们的流量要么是本机回环、要么是同一份流量的另一跳，
    /// 计进去就是<b>重复计数</b>——那会让网速看起来比实际高一倍。</para>
    /// <para><b>为什么仍允许显式指定</b>：bond 环境下真实出口是 <c>bond0</c>，
    /// 而它的成员 <c>bond0.100</c> 等也带虚拟前缀；此时由部署者点名更可靠。</para>
    /// </remarks>
    public static IReadOnlyList<NetworkInterfaceSample> SelectNetworkInterfaces(
        IReadOnlyList<NetworkInterfaceSample> all,
        IReadOnlyCollection<string>? wanted,
        out IReadOnlyList<string> missing)
    {
        ArgumentNullException.ThrowIfNull(all);

        if (wanted is null || wanted.Count == 0)
        {
            missing = Array.Empty<string>();

            return all
                .Where(sample => !IsExcludedInterface(sample.Name))
                .ToList();
        }

        var wantedSet = new HashSet<string>(wanted, StringComparer.Ordinal);
        var found = new HashSet<string>(StringComparer.Ordinal);

        var selected = new List<NetworkInterfaceSample>();

        foreach (NetworkInterfaceSample sample in all)
        {
            if (!wantedSet.Contains(sample.Name))
            {
                continue;
            }

            found.Add(sample.Name);
            selected.Add(sample);
        }

        missing = wantedSet.Where(name => !found.Contains(name)).ToList();

        return selected;
    }

    /// <summary>
    /// 该接口是否属于「默认排除」的回环或虚拟接口。
    /// </summary>
    /// <param name="name">接口名。</param>
    /// <returns>需要排除时返回 <see langword="true"/>。</returns>
    private static bool IsExcludedInterface(string name)
    {
        if (name == "lo")
        {
            return true;
        }

        string[] prefixes = ["docker", "veth", "br-", "virbr", "cni", "flannel", "tunl", "kube"];

        foreach (string prefix in prefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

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
    /// <summary>内核时钟节拍数（USER_HZ）。Linux 上几乎恒为 100。</summary>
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
    /// <item><b>虚拟机时间单独一族且从 user/nice 里扣除</b>：guest 时间已经算在 user 里、
    /// guest_nice 算在 nice 里，不扣就会把虚拟机时间重复计入宿主机。
    /// 扣减后另出一族 <c>node_cpu_guest_seconds_total</c>，其 mode 沿用 <c>user</c> / <c>nice</c>。</item>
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

            if (cpu.Length == 0 || !cpu.All(char.IsAsciiDigit))
            {
                // 聚合行（"cpu" 后面没有编号）在这里被排除。
                continue;
            }

            var values = new double[fields.Length - 1];
            bool parsed = true;

            for (int i = 0; i < values.Length; i++)
            {
                if (!double.TryParse(fields[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
                {
                    parsed = false;
                    break;
                }
            }

            if (!parsed)
            {
                continue;
            }

            double user = values[0];
            double nice = values[1];
            double guest = values.Length > 8 ? values[8] : 0;
            double guestNice = values.Length > 9 ? values[9] : 0;

            if (guest != 0)
            {
                user -= guest;
                nice -= guestNice;
            }

            // 注意这里用的是**扣减后**的 user / nice，不是原始的 values[0] / values[1]——
            // 用原始值等于没扣，虚拟机时间会被重复计入宿主机 CPU 使用率。
            double[] modeValues = [user, nice, values[2], values[3], values[4], values[5], values[6], values[7]];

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
                && long.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long bootTime))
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

            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                continue;
            }

            if (parts.Length > 1)
            {
                if (!string.Equals(parts[1], "kB", StringComparison.Ordinal))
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

        return double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out load1)
            && double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out load5)
            && double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out load15);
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
}
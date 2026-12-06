using Whalefleet.Agent.Transport;

namespace Whalefleet.Agent;

/// <summary>
/// 宿主机指标采集器：读 <c>/proc</c>，产出一次采样。
/// </summary>
/// <remarks>
/// <para><b>只做 IO，解析全在 <see cref="ProcMetricsParser"/></b>：这样采集路径没有分支，
/// 规则全在可单测的纯函数里。</para>
/// <para><b>容器内的口径提醒</b>：Agent 跑在容器里时，<c>/proc/stat</c> 与
/// <c>/proc/meminfo</c> 默认呈现的是<b>宿主机</b>的 CPU 与内存（除非用了 lxcfs 之类的
/// 虚拟化文件系统）。这与 node_exporter 跑在容器里的行为一致，
/// 因此面板上「主机视角」是准的，「容器视角」不是。</para>
/// </remarks>
internal sealed class HostMetricsCollector(TimeProvider time)
{
    private const string StatPath = "/proc/stat";
    private const string MeminfoPath = "/proc/meminfo";
    private const string LoadAveragePath = "/proc/loadavg";

    /// <summary>
    /// 采集一次宿主机指标。
    /// </summary>
    /// <returns>本次采样。</returns>
    /// <exception cref="IOException">读取 <c>/proc</c> 失败。</exception>
    /// <remarks>
    /// <b>失败要抛出去</b>：调用方（直连拉取 / 边缘上报）据此判定「本次没有指标」，
    /// 而不是把一份半截数据当成真的送上去。
    /// </remarks>
    public HostMetricsSample Collect()
    {
        string stat = File.ReadAllText(StatPath);
        string meminfo = File.ReadAllText(MeminfoPath);
        string loadAverage = File.ReadAllText(LoadAveragePath);

        double load1;
        double load5;
        double load15;

        if (!ProcMetricsParser.TryParseLoadAverage(loadAverage, out load1, out load5, out load15))
        {
            // 解析失败：负载记 0，而不是留下不确定的值——
            // 一个假的负载数字比「没有负载数据」更难被察觉。
            load1 = 0;
            load5 = 0;
            load15 = 0;
        }

        return new HostMetricsSample(
            ProcMetricsParser.ParseCpuTimes(stat),
            load1,
            load5,
            load15,
            ProcMetricsParser.ParseBootTimeSeconds(stat),
            time.GetUtcNow().ToUnixTimeMilliseconds() / 1000.0,
            ProcMetricsParser.ParseMeminfo(meminfo));
    }
}
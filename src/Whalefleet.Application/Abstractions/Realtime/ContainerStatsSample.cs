namespace Whalefleet.Application.Abstractions.Realtime;

/// <summary>
/// 一次容器资源采样。
/// </summary>
/// <remarks>
/// <para><b>为什么是「一次快照」而不是累计值</b>：Docker 的 stats 接口给出的是
/// <c>cpu_stats</c> / <c>precpu_stats</c> 这类<b>累计计数</b>，CPU 百分比必须由相邻两帧相减得到。
/// 把换算放在服务端做，客户端拿到的就是可直接显示的百分比——
/// 否则每家的换算公式稍有不同，同一台机器会显示出不同的 CPU 占用。</para>
/// <para><b>为什么网络是收发两个方向</b>：容器的「网络 I/O」在运维里通常问的是两个方向
/// （下载了多少、传了多少），合成一个数字会丢掉「只出不进」这类排查线索。</para>
/// </remarks>
/// <param name="ContainerId">容器标识。</param>
/// <param name="CpuPercent">CPU 占用百分比（0–100，可超过 100 表示多核并行）。</param>
/// <param name="MemoryUsage">内存占用字节数。</param>
/// <param name="MemoryLimit">内存上限字节数；守护进程未设限时为 0。</param>
/// <param name="NetworkRxBytes">累计接收字节数。</param>
/// <param name="NetworkTxBytes">累计发送字节数。</param>
/// <param name="NetworkRxBytesPerSecond">
/// 接收速率（字节/秒）；<b>首帧为 <see langword="null"/></b>——速率必须由相邻两帧相减得到，
/// 第一帧没有「前一帧」，算出来要么是 0（看着像没流量）要么是天文数字。
/// </param>
/// <param name="NetworkTxBytesPerSecond">发送速率（字节/秒）；首帧同样为 <see langword="null"/>。</param>
/// <param name="DiskReadBytesPerSecond">
/// 磁盘读取速率（字节/秒）。
/// **首帧为 <see langword="null"/>**——与网络同理，速率要由相邻两帧相减得到；
/// 守护进程**没给 blkio**（老版本 / 未开启 io 控制器）时同样是 <see langword="null"/>，
/// 因为那是「不可采集」，**不是 0**。
/// </param>
/// <param name="DiskWriteBytesPerSecond">磁盘写入速率（字节/秒）；首帧同样为 <see langword="null"/>。</param>
/// <param name="Timestamp">采样时刻（UTC）。</param>
/// <remarks>
/// <para><b>为什么同时保留累计值与速率</b>：详情页的数值卡展示的是「累计收发」（运维关心总量），
/// 而图表与 sparkline 必须用速率（累计值画出来是一条单调上升的直线，看不出任何突变）。</para>
/// <para><b>磁盘为什么也只给速率</b>：容器的磁盘 I/O 来自 Docker 的
/// <c>blkio_stats.io_service_bytes_recursive</c>（按 <c>Read</c> / <c>Write</c> 方向分的累计字节）。
/// 累计值同样单调上升 ⇒ 画图必须用速率；而累计总量目前**没有任何界面在用**，
/// 放进采样帧只会让实时通道的载荷白白变大。</para>
/// </remarks>
public sealed record ContainerStatsSample(
    string ContainerId,
    double CpuPercent,
    long MemoryUsage,
    long MemoryLimit,
    long NetworkRxBytes,
    long NetworkTxBytes,
    double? NetworkRxBytesPerSecond,
    double? NetworkTxBytesPerSecond,
    double? DiskReadBytesPerSecond,
    double? DiskWriteBytesPerSecond,
    DateTimeOffset Timestamp);

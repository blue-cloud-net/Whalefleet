using System.Runtime.InteropServices;

namespace Whalefleet.Agent.Transport;

/// <summary>
/// Linux 文件系统容量查询（<c>statvfs</c>）。
/// </summary>
/// <remarks>
/// <para><b>为什么自己 P/Invoke</b>：.NET 没有内置的 <c>statvfs</c> 绑定，
/// 而「磁盘使用率」必须与宿主机 <c>df -P</c> 对得上——口径差一点点，
/// 用户就会拿界面上的百分比和 <c>df</c> 对账，然后认为界面在骗人。</para>
/// <para><b>口径（与 <c>df -P</c> 一致）</b>：
/// 总量 = <c>f_blocks × f_frsize</c>；
/// 已用 = <c>(f_blocks − f_bfree) × f_frsize</c>；
/// 可用 = <c>f_bavail × f_frsize</c>（<b>不是</b> <c>f_bfree</c>——后者含特权用户才能用的块）；
/// 使用率 = 已用 / (已用 + 可用)。</para>
/// <para><b>不是 Linux 时直接返回「不支持」</b>：Windows Docker Desktop、macOS 与
/// Windows 原生宿主机都不在 0.19 的采集范围内（见
/// <c>docs/v0.19.0-host-performance-plan.md</c>），此时给一个假数字比留空更糟。</para>
/// </remarks>
public static class LinuxFileSystem
{
    /// <summary>
    /// <c>statvfs</c> 的结构体布局（Linux x86_64 / arm64 的 <c>struct statvfs</c>）。
    /// </summary>
    /// <remarks>
    /// 字段全是 <see cref="ulong"/>（64 位下 8 字节），末尾是 6 个 <see cref="int"/> 保留位。
    /// ⚠️ 布局必须与 C 结构一致：<see cref="MarshalAsAttribute"/> 决定逐字段的编解码方式，
    /// 少一个保留位会让后面的字段整体错位，读出来的容量是天文数字。
    /// </remarks>
    [StructLayout(LayoutKind.Sequential)]
    private struct StatVfs
    {
        public ulong F_bsize;
        public ulong F_frsize;
        public ulong F_blocks;
        public ulong F_bfree;
        public ulong F_bavail;
        public ulong F_files;
        public ulong F_ffree;
        public ulong F_favail;
        public ulong F_fsid;
        public ulong F_flag;
        public ulong F_namemax;
        public int Spare0;
        public int Spare1;
        public int Spare2;
        public int Spare3;
        public int Spare4;
        public int Spare5;
    }

    /// <summary>
    /// 调用 libc 的 <c>statvfs</c>。
    /// </summary>
    /// <param name="path">被测路径（按 ANSI/UTF-8 封送，Linux 路径本身就是字节序列）。</param>
    /// <param name="buffer">容量口径。</param>
    /// <returns>0 表示成功。</returns>
    [DllImport("libc", SetLastError = true)]
    private static extern int statvfs(
        [MarshalAs(UnmanagedType.LPStr)] string path, out StatVfs buffer);

    /// <summary>
    /// 查询指定路径所在文件系统的容量。
    /// </summary>
    /// <param name="path">被测路径（同一文件系统上的任意路径）。</param>
    /// <param name="sample">容量口径；失败时为 <see langword="null"/>。</param>
    /// <param name="reason">失败原因码（见 <see cref="MetricItemReasons"/>）；成功时为 <see langword="null"/>。</param>
    /// <returns>成功返回 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>失败不抛异常</b>：磁盘容量只是五项指标之一，读不到时其余指标照常上报，
    /// 界面把这一项标成缺值 + 原因即可。
    /// </remarks>
    public static bool TryGetDiskUsage(string path, out DiskSample? sample, out string? reason)
    {
        sample = null;
        reason = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            reason = MetricItemReasons.NotMounted;
            return false;
        }

        if (!OperatingSystem.IsLinux())
        {
            reason = MetricItemReasons.UnsupportedPlatform;
            return false;
        }

        StatVfs buffer;

        try
        {
            if (statvfs(path, out buffer) != 0)
            {
                // errno：ENOENT ⇒ 路径没挂进来；EACCES ⇒ 挂进来了但读不了。
                int error = Marshal.GetLastWin32Error();
                reason = error == 13 ? MetricItemReasons.PermissionDenied : MetricItemReasons.NotMounted;
                return false;
            }
        }
        catch (DllNotFoundException)
        {
            reason = MetricItemReasons.UnsupportedPlatform;
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            reason = MetricItemReasons.UnsupportedPlatform;
            return false;
        }

        double unit = buffer.F_frsize > 0 ? buffer.F_frsize : buffer.F_bsize;
        if (unit <= 0)
        {
            reason = MetricItemReasons.ParseFailed;
            return false;
        }

        double total = buffer.F_blocks * unit;
        double used = (buffer.F_blocks - buffer.F_bfree) * unit;
        double available = buffer.F_bavail * unit;

        if (total <= 0 || used < 0 || available < 0)
        {
            reason = MetricItemReasons.ParseFailed;
            return false;
        }

        // 与 df 一致：已用 / (已用 + 非特权可用)。
        double denominator = used + available;
        double percent = denominator > 0 ? (used / denominator) * 100 : 0;

        sample = new DiskSample(path, total, used, available, Math.Min(100, Math.Max(0, percent)));
        return true;
    }
}

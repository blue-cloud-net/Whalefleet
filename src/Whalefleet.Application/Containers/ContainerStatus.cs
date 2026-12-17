namespace Whalefleet.Application.Containers;

/// <summary>
/// 容器状态文本的解析入口（运行态判定 + 退出码 + 「失败」判定）。
/// </summary>
/// <remarks>
/// <para><b>为什么退出码要从状态文本里解析</b>：容器<b>列表</b>接口拿不到结构化的退出码——
/// <c>/containers/json</c> 只给一个 <c>Status</c> 文本（形如 <c>Exited (137) 5 minutes ago</c>），
/// 而退出码只出现在 inspect 的 <c>State.ExitCode</c> 里。分面计数要覆盖
/// <b>整台主机</b>的容器，为此给每个容器发一次 inspect 是不成的（那是 N 次守护进程往返）。
/// 因此这里解析状态文本：与 <see cref="ContainerHealth"/> 解析 <c>(healthy)</c> 是同一套路，
/// 都是「列表接口只有一个文本，那就从这个文本里读出结构化事实」。</para>
/// </remarks>
public static class ContainerStatus
{
    /// <summary>
    /// 列表 <c>Status</c> 文本里已退出容器的前缀。
    /// </summary>
    /// <remarks>
    /// Docker 的写法是 <c>Exited (0) 3 minutes ago</c>（退出码在圆括号里）；
    /// 死掉的容器写成 <c>Dead (137) 3 minutes ago</c>。
    /// </remarks>
    private const string _exitedMarker = "Exited (";

    /// <summary>
    /// 列表 <c>Status</c> 文本里已死亡容器的前缀。
    /// </summary>
    private const string _deadMarker = "Dead (";

    /// <summary>
    /// 判断容器是否处于「运行类」状态。
    /// </summary>
    /// <param name="state">Docker 原始状态文本。</param>
    /// <returns>运行中 / 已暂停 / 重启中返回 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>已暂停与重启中算「运行类」</b>：它们都还占着资源、还连着端口，
    /// 对「这个服务还活着吗」这个问题而言答案是「活着」。
    /// 守护进程自己判定「运行中」时用的也是这一套口径（<c>docker ps</c> 会列出它们）。
    /// </remarks>
    public static bool IsRunning(string? state) => state?.Trim().ToLowerInvariant() switch
    {
        "running" or "paused" or "restarting" => true,
        _ => false,
    };

    /// <summary>
    /// 从容器列表的 <c>Status</c> 文本解析退出码。
    /// </summary>
    /// <param name="status">列表项的状态文本（如 <c>Exited (137) 5 minutes ago</c>）。</param>
    /// <returns>退出码；容器仍在运行、从未启动、或文本无法解析时返回 <see langword="null"/>。</returns>
    public static int? ParseExitCode(string? status)
    {
        if (String.IsNullOrEmpty(status))
        {
            return null;
        }

        var start = IndexOfDigitsStart(status);

        if (start < 0)
        {
            return null;
        }

        var end = status.IndexOf(')', start);

        if (end < 0)
        {
            return null;
        }

        var digits = status[start..end].Trim();

        return Int32.TryParse(digits, out var code) ? code : null;
    }

    /// <summary>
    /// 找出退出码数字的起始位置。
    /// </summary>
    /// <param name="status">状态文本。</param>
    /// <returns>数字的起始下标；文本里没有退出码时返回 -1。</returns>
    /// <remarks>
    /// 两种写法（<c>Exited (</c> 与 <c>Dead (</c>）**长度不同**，
    /// 因此这里直接返回「数字开始的位置」，而不是「括号开始的位置」——
    /// 否则 <c>Dead (</c> 会多跳过两个字符，解析出来的是错的值。
    /// </remarks>
    private static int IndexOfDigitsStart(string status)
    {
        var exited = status.IndexOf(_exitedMarker, StringComparison.OrdinalIgnoreCase);
        var dead = status.IndexOf(_deadMarker, StringComparison.OrdinalIgnoreCase);

        if (exited >= 0 && (dead < 0 || exited < dead))
        {
            return exited + _exitedMarker.Length;
        }

        if (dead >= 0)
        {
            return dead + _deadMarker.Length;
        }

        return -1;
    }

    /// <summary>
    /// Docker 标记为 dead 的容器归入「失败」。已退出的容器按已停止处理。
    /// </summary>
    /// <param name="state">Docker 原始状态文本。</param>
    /// <returns>状态为 dead 时返回 <see langword="true"/>。</returns>
    public static bool IsFailed(string? state) =>
        String.Equals(state?.Trim(), "dead", StringComparison.OrdinalIgnoreCase);
}

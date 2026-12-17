using System.Formats.Tar;

namespace Whalefleet.Application.Files;

/// <summary>
/// tar 条目头的快照（脱离 <see cref="TarReader"/> 存活期后仍可用）。
/// </summary>
/// <param name="Name">条目名。</param>
/// <param name="EntryType">条目类型。</param>
/// <param name="Length">条目自身的数据长度（字节）；目录为 0。</param>
/// <param name="ModificationTime">修改时间。</param>
/// <param name="LinkName">链接目标。</param>
/// <param name="Mode">权限位。</param>
public sealed record TarEntrySnapshot(
    string Name,
    TarEntryType EntryType,
    long Length,
    DateTimeOffset ModificationTime,
    string LinkName,
    UnixFileMode Mode);

/// <summary>
/// <b>有界地</b>扫描 tar 条目头。
/// </summary>
/// <remarks>
/// <para><b>为什么必须有界</b>：Docker 的 <c>/containers/{id}/archive</c> 对一个目录返回的是
/// <b>整棵子树</b>的 tar——实测 mysql 容器的 <c>/</c> 是 <b>26 GB / 11192 个条目</b>
/// （而 <c>ls -a /</c> 只有 22 个顶层条目）。而「列目录」只需要<b>第一层</b>。
/// 不设上限时，一次列目录会把整棵子树从守护进程搬一遍：实测耗时 70 秒以上，
/// 页面表现为「空目录 + 30 秒超时」。</para>
/// <para><b>为什么能在中途停下</b>：tar 是<b>顺序</b>格式，要读到下一个条目的头，
/// 必须先读过上一个条目的数据。但反过来也成立——<b>只要还没读过下一个条目的头，
/// 就不需要回退</b>。因此「读到第 N 个条目就停」是安全的。</para>
/// <para><b>停在这里之后必须取消请求</b>：否则守护进程会继续生成剩下的 tar，
/// 那 26 GB 照样会被传过来。<b>取消</b>与「直接断开」的区别在于：
/// 取消会让守护进程立刻停止生成，而不是写到一个断掉的连接上才失败。</para>
/// <para><b>截断结果是「按名字排序的前一段」</b>：Docker 生成的 tar 是<b>字典序深度优先</b>，
/// 所以顶层条目的名字是<b>非递减</b>的。截断因此一定落在名字序的某个前缀上——
/// 调用方必须<b>如实告知</b>用户「只显示了前一部分」，否则用户会以为目录里就这么些东西。</para>
/// </remarks>
public static class TarEntryScanner
{
    /// <summary>
    /// tar 的块大小（字节）：条目头固定 512 字节，数据按 512 对齐。
    /// </summary>
    private const int _tarBlockSize = 512;

    /// <summary>
    /// 扫描 tar 的条目头，最多读到 <paramref name="maxEntries"/> 个条目、
    /// 或累计声明大小达到 <paramref name="maxBytes"/> 为止。
    /// </summary>
    /// <param name="archive">归档流（tar 字节流）。</param>
    /// <param name="maxEntries">条目数上限。</param>
    /// <param name="maxBytes">累计声明大小上限（字节）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>读到的条目快照，以及是否因上限而截断。</returns>
    /// <remarks>
    /// <para><b>为什么上限按「声明大小」算而不是「实际读了多少」算</b>：
    /// tar 条目头里写着这个条目的数据长度，读到它时数据还没被读——
    /// 所以「累计声明大小」是<b>已经读掉的字节数加上最后一个条目的数据长度</b>，
    /// 它是一个<b>上界</b>。用上界当上限意味着实际传输量只会更少，不会更多。</para>
    /// </remarks>
    public static async Task<(IReadOnlyList<TarEntrySnapshot> Entries, bool Truncated)> ScanAsync(
        Stream archive,
        int maxEntries,
        long maxBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        var entries = new List<TarEntrySnapshot>();
        var consumed = 0L;
        var truncated = false;

        // leaveOpen: true —— 归档流由调用方负责关（它背后是 HTTP 响应，
        // 关闭语义与取消请求的时机有关联，不该在这里被隐式决定）。
        using var reader = new TarReader(archive, leaveOpen: true);

        TarEntry? entry;

        while ((entry = await reader
            .GetNextEntryAsync(cancellationToken: cancellationToken)
            .ConfigureAwait(false)) is not null)
        {
            // ⚠️ 必须在 reader 存活期间把元数据取完：
            // reader 一旦释放，entry 上的部分属性就不再可靠（实测会抛 ObjectDisposedException，
            // 而那个异常会被兑成 9999/500——看起来完全不像「文件浏览坏了」）。
            entries.Add(new TarEntrySnapshot(
                entry.Name,
                entry.EntryType,
                entry.Length,
                entry.ModificationTime,
                entry.LinkName,
                entry.Mode));

            consumed += _tarBlockSize + entry.Length;

            if (entries.Count >= maxEntries || consumed >= maxBytes)
            {
                // 到此为止：下一个条目的头还没被读，不需要回退。
                truncated = true;
                break;
            }
        }

        return (entries, truncated);
    }
}

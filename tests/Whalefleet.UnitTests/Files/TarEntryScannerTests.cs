using System.Formats.Tar;

using FluentAssertions;

using Whalefleet.Application.Files;

using Xunit;

namespace Whalefleet.UnitTests.Files;

/// <summary>
/// <see cref="TarEntryScanner"/> 的边界测试。
/// </summary>
/// <remarks>
/// 这个类挡的是「一次列目录要从守护进程搬多少东西」——Docker 的 archive 端点对目录返回
/// 整棵子树的 tar（实测 mysql 容器的 <c>/</c> 是 26 GB），不设上限时页面会挂 70 秒以上。
/// 因此这里守三件事：① 条目数上限会截断；② 字节上限会截断；
/// ③ <b>截断结果是按名字排序的前一段</b>（Docker 的 tar 是字典序深度优先），
/// 所以界面可以如实告诉用户「只显示了前一部分」。
/// </remarks>
public class TarEntryScannerTests
{
    /// <summary>
    /// 截断后应当保留下来的名字前缀（按字典序）。
    /// </summary>
    private static readonly string[] _expectedPrefixNames = ["a/", "a/child"];

    [Fact]
    public async Task ScanAsync_ShouldReturnAllEntriesWhenUnderLimits()
    {
        using var archive = BuildArchive(("a.txt", 3), ("b.txt", 5));

        var (entries, truncated) = await TarEntryScanner.ScanAsync(archive, 100, 1024 * 1024);

        truncated.Should().BeFalse();
        entries.Select(entry => entry.Name).Should().Equal("a.txt", "b.txt");
    }

    [Fact]
    public async Task ScanAsync_ShouldTruncateWhenEntryLimitReached()
    {
        using var archive = BuildArchive(("a.txt", 3), ("b.txt", 5), ("c.txt", 7));

        var (entries, truncated) = await TarEntryScanner.ScanAsync(archive, 2, 1024 * 1024);

        truncated.Should().BeTrue();
        entries.Should().HaveCount(2, "上限是「读到第 N 个为止」，第 N 个本身要带上");
    }

    [Fact]
    public async Task ScanAsync_ShouldTruncateWhenByteLimitReached()
    {
        using var archive = BuildArchive(("a.txt", 3), ("b.txt", 5), ("c.txt", 7));

        // 每个条目的「声明大小」= 512 字节头 + 数据长度：第一个条目就已经 515 字节。
        var (entries, truncated) = await TarEntryScanner.ScanAsync(archive, 100, 600);

        truncated.Should().BeTrue();
        entries.Should().HaveCount(2);
    }

    [Fact]
    public async Task ScanAsync_ShouldKeepNameOrderedPrefixWhenTruncated()
    {
        // 模拟 Docker 的字典序深度优先 tar：
        // 顶层目录按名字递增出现，而每个顶层目录的子树紧跟其后。
        using var archive = BuildArchive(
            ("a/", 0),
            ("a/child", 0),
            ("b/", 0),
            ("b/child", 0),
            ("c/", 0));

        var (entries, truncated) = await TarEntryScanner.ScanAsync(archive, 100, 600);

        truncated.Should().BeTrue();
        // ⚠️ Equal 的 params 重载会把最后一个字符串当成**期望值**而不是说明——
        // 所以期望值要包成数组，才能把说明文字传给 because。
        entries.Select(entry => entry.Name).Should().Equal(
            _expectedPrefixNames,
            "截断必须落在名字序的前缀上——界面据此才能说清「只显示了前一部分」");
    }

    [Fact]
    public async Task ScanAsync_ShouldReadEntryMetadata()
    {
        using var archive = BuildArchive(("a.txt", 3));

        var (entries, _) = await TarEntryScanner.ScanAsync(archive, 100, 1024 * 1024);

        var entry = entries.Should().ContainSingle().Subject;
        entry.Length.Should().Be(3, "条目头里的长度要能被上层用（界面显示文件大小）");
        entry.EntryType.Should().Be(TarEntryType.RegularFile);
    }

    /// <summary>
    /// 造一份内存 tar：条目名按给定顺序写入，数据长度取给定值。
    /// </summary>
    private static MemoryStream BuildArchive(params (string Name, int Length)[] entries)
    {
        var buffer = new MemoryStream();

        using (var writer = new TarWriter(buffer, TarEntryFormat.Ustar, leaveOpen: true))
        {
            foreach (var (name, length) in entries)
            {
                // ⚠️ TarWriter 的 WriteEntry(string, string) 的第一个参数是**磁盘路径**，
                // 不是条目名——写内存内容必须走 TarEntry.DataStream。
                var entry = new UstarTarEntry(TarEntryType.RegularFile, name);
                entry.DataStream = new MemoryStream(new byte[length]);
                writer.WriteEntry(entry);
            }
        }

        buffer.Position = 0;

        return buffer;
    }
}

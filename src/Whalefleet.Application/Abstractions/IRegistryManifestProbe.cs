namespace Whalefleet.Application.Abstractions;

/// <summary>
/// 一次仓库清单探测的结论分类。
/// </summary>
/// <remarks>
/// <b>分类而不是抛异常</b>：探测失败是<b>结果</b>——「仓库要求授权」与
/// 「网络不通」对用户的含义完全不同（前者去配仓库凭据，后者查网络），
/// 而两者都不该让整个扫描中断。
/// </remarks>
public enum RegistryProbeStatus
{
    /// <summary>
    /// 拿到了清单摘要。
    /// </summary>
    Digest,

    /// <summary>
    /// 仓库里没有这个标签（镜像名或标签写错）。
    /// </summary>
    NotFound,

    /// <summary>
    /// 仓库要求授权，且当前凭据不足以访问（含凭据缺失）。
    /// </summary>
    Unauthorized,

    /// <summary>
    /// 被限流（Docker Hub 匿名拉取的主要失败原因）。
    /// </summary>
    RateLimited,

    /// <summary>
    /// 仓库不可达（DNS / 连接 / 超时 / TLS）。
    /// </summary>
    Unreachable,
}

/// <summary>
/// 仓库清单探测结果。
/// </summary>
/// <param name="Status">结论分类。</param>
/// <param name="Digest">清单摘要（<c>sha256:…</c>）；仅在
/// <see cref="RegistryProbeStatus.Digest"/> 时有值。</param>
/// <param name="Message">给用户看的一句话说明；可为空。</param>
public sealed record RegistryProbeResult(
    RegistryProbeStatus Status,
    string? Digest = null,
    string? Message = null)
{
    /// <summary>
    /// 是否拿到了摘要。
    /// </summary>
    public bool Succeeded => this.Status == RegistryProbeStatus.Digest && this.Digest is not null;
}

/// <summary>
/// 远端镜像发布时间的探测结果。
/// </summary>
/// <param name="PublishedAt">
/// 镜像配置里的 <c>created</c> 时刻（UTC）；查不到时为空。
/// </param>
/// <param name="Message">给排查看的一句话说明；可为空。</param>
/// <remarks>
/// <para><b>取的是「构建时刻」不是「推送时刻」</b>：Registry 只在<b>镜像配置</b>里
/// 留时间戳（<c>created</c>），推送时刻没有任何仓库会给——
/// 清单的 <c>Last-Modified</c> 在加速器上会是「缓存写入时刻」，那是假的时间。
/// 因此这里给的是 <c>docker images</c> 里那个「创建时间」，
/// 对绝大多数镜像它与推送时刻只差几分钟（CI 里 build 完就 push）。</para>
/// <para><b>查不到就是查不到</b>：这不是检查结论的一部分，只是附带的说明，
/// 所以失败<b>不改变</b>「有更新 / 已是最新」的判定，只是不给这个时间。</para>
/// </remarks>
public sealed record RegistryPublishedAtResult(
    DateTimeOffset? PublishedAt = null,
    string? Message = null)
{
    /// <summary>
    /// 是否拿到了发布时间。
    /// </summary>
    public bool Succeeded => this.PublishedAt is not null;
}

/// <summary>
/// 仓库清单探测：问仓库「这个标签现在指向哪个摘要」。
/// </summary>
/// <remarks>
/// <para><b>为什么不用 Docker 客户端</b>：Docker 客户端只会跟守护进程说话，
/// 而守护进程的 <c>pull</c> 会<b>真的拉下镜像层</b>——
/// 「检查有没有更新」不该产生几百 MB 流量。这里只发一个 <c>HEAD</c>，
/// 读 <c>Docker-Content-Digest</c> 响应头。</para>
/// <para><b>抽象放在 Application</b>：它抽象的是「某种外部系统」（仓库 HTTP API），
/// 具体实现（Bearer 换令牌 / Basic 凭据 / 镜像加速器）在 Infrastructure。</para>
/// </remarks>
public interface IRegistryManifestProbe
{
    /// <summary>
    /// 探测某个标签当前的清单摘要。
    /// </summary>
    /// <param name="repository">仓库名（可含仓库主机前缀，如
    /// <c>harbor.local:5000/app</c>）。</param>
    /// <param name="tag">标签（如 <c>latest</c>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>探测结论；<b>不抛</b>「不可达 / 需授权 / 被限流」这类异常。</returns>
    Task<RegistryProbeResult> ProbeAsync(
        string repository,
        string tag,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 探测某个标签当前指向的版本的发布时间（镜像配置里的 <c>created</c>）。
    /// </summary>
    /// <param name="repository">仓库名（可含仓库主机前缀）。</param>
    /// <param name="tag">标签（如 <c>latest</c>）。</param>
    /// <param name="os">目标平台操作系统（如 <c>linux</c>）；多架构镜像里用来挑对应的那份清单。</param>
    /// <param name="architecture">目标平台架构（如 <c>amd64</c>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>探测结果；<b>不抛</b>「不可达 / 需授权 / 被限流」这类异常。</returns>
    /// <remarks>
    /// <para><b>为什么单开一个方法</b>：摘要用一个 <c>HEAD</c> 就能问出来，
    /// 而发布时间要把<b>清单</b>（多架构时还要再取一份子清单）拉下来，
    /// 再取<b>镜像配置</b>那个 blob——请求数是摘要的三倍。
    /// 若合成一次调用，每个镜像每次检查都要付这份钱，
    /// 而绝大多数镜像并没有更新，白付的就成了常态。</para>
    /// <para><b>失败不影响检查结论</b>：拿不到时间只是不给这个附注，
    /// 「有更新 / 已是最新」的判定不受影响。</para>
    /// </remarks>
    Task<RegistryPublishedAtResult> ProbePublishedAtAsync(
        string repository,
        string tag,
        string? os = null,
        string? architecture = null,
        CancellationToken cancellationToken = default);
}

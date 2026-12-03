namespace Whalefleet.Core.Images;

/// <summary>
/// 某个容器「按它实际用的那个镜像」检查更新的结论。
/// </summary>
/// <remarks>
/// <para><b>与 <see cref="ImageUpdateState"/> 是两件事</b>：策略状态说的是
/// 「我对这个镜像的跟踪到了哪一步」，容器状态说的是「这个容器现在跑着的镜像
/// 离仓库里的最新版有多远」。合并会让界面上出现「策略已应用，但这个容器还是旧的」
/// 这种自相矛盾的状态。</para>
/// <para><b><see cref="Undeterminable"/> 必须单列</b>：摘要固定的镜像、仓库不可达、
/// 仓库要授权——这些都<em>不是</em>「检查失败」。塞进失败档的后果是列表上出现
/// 一片红色，用户从此不再相信这一列；而它们各自需要的处置完全不同
/// （改引用 / 配凭据 / 换网络），红色「重试」按钮对它们一个都不对症。</para>
/// </remarks>
public enum ContainerImageUpdateState
{
    /// <summary>
    /// 尚未检查过（本地还没问过仓库）。
    /// </summary>
    Unchecked,

    /// <summary>
    /// 仓库里的摘要与本地一致（已是最新）。
    /// </summary>
    Current,

    /// <summary>
    /// 仓库里有更新的摘要（拉取后重建即可升级）。
    /// </summary>
    Available,

    /// <summary>
    /// 无法判定（原因见 <see cref="ContainerImageUpdateReason"/>）。
    /// </summary>
    Undeterminable,

    /// <summary>
    /// 检查过程本身出错（原因见 <see cref="ContainerImageUpdateReason"/>）。
    /// </summary>
    Failed,
}

/// <summary>
/// <see cref="ContainerImageUpdateState"/> 的接口文本形态（kebab-case）。
/// </summary>
public static class ContainerImageUpdateStateText
{
    /// <summary>
    /// 枚举 → 文本。
    /// </summary>
    /// <param name="state">检查结论。</param>
    /// <returns>文本形态。</returns>
    public static string ToText(ContainerImageUpdateState state) => state switch
    {
        ContainerImageUpdateState.Unchecked => "unchecked",
        ContainerImageUpdateState.Current => "current",
        ContainerImageUpdateState.Available => "available",
        ContainerImageUpdateState.Undeterminable => "undeterminable",
        ContainerImageUpdateState.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "未知的容器镜像更新状态"),
    };

    /// <summary>
    /// 文本 → 枚举（大小写与首尾空白不敏感）。
    /// </summary>
    /// <param name="text">文本形态。</param>
    /// <returns>检查结论。</returns>
    /// <exception cref="FormatException">文本不是已知的状态。</exception>
    public static ContainerImageUpdateState Parse(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        return text.Trim().ToLowerInvariant() switch
        {
            "unchecked" => ContainerImageUpdateState.Unchecked,
            "current" => ContainerImageUpdateState.Current,
            "available" => ContainerImageUpdateState.Available,
            "undeterminable" => ContainerImageUpdateState.Undeterminable,
            "failed" => ContainerImageUpdateState.Failed,
            _ => throw new FormatException($"未知的容器镜像更新状态：{text}"),
        };
    }
}

/// <summary>
/// 容器镜像更新「无法判定」或「检查失败」的具体原因。
/// </summary>
/// <remarks>
/// <para><b>为什么要有原因</b>：状态只说「查不到」，用户还是不知道该做什么。
/// 而这些原因对应的处置互不相同——固定摘要要改引用、缺凭据要去配 registry、
/// 仓库不可达要换网络。界面把它们摊开，各自给一句可执行的话，
/// 比一句统一的「检查失败」有用得多。</para>
/// <para><b>为什么放 Core</b>：这是封闭集合，且接口与前端都要按同一份取值理解。</para>
/// </remarks>
public enum ContainerImageUpdateReason
{
    /// <summary>
    /// 无特殊原因（判定成功）。
    /// </summary>
    None,

    /// <summary>
    /// 镜像引用固定在摘要上（<c>repo@sha256:…</c>），本来就没有「更新」这回事。
    /// </summary>
    DigestPinned,

    /// <summary>
    /// 本地镜像没有仓库摘要（多半是本地构建的镜像），无从比较。
    /// </summary>
    NoRepoDigest,

    /// <summary>
    /// 容器没有可用的镜像引用。
    /// </summary>
    NoImageReference,

    /// <summary>
    /// 仓库里没有这个标签。
    /// </summary>
    RegistryNotFound,

    /// <summary>
    /// 仓库需要认证，而本机没有可用凭据。
    /// </summary>
    RegistryUnauthorized,

    /// <summary>
    /// 仓库限流（稍后重试即可）。
    /// </summary>
    RegistryRateLimited,

    /// <summary>
    /// 仓库不可达（网络问题或仓库宕了）。
    /// </summary>
    RegistryUnreachable,

    /// <summary>
    /// 检查过程本身出错（读取容器 / 镜像失败）。
    /// </summary>
    ProbeFailed,
}

/// <summary>
/// <see cref="ContainerImageUpdateReason"/> 的接口文本形态（kebab-case）。
/// </summary>
public static class ContainerImageUpdateReasonText
{
    /// <summary>
    /// 枚举 → 文本。
    /// </summary>
    /// <param name="reason">原因。</param>
    /// <returns>文本形态。</returns>
    public static string ToText(ContainerImageUpdateReason reason) => reason switch
    {
        ContainerImageUpdateReason.None => "none",
        ContainerImageUpdateReason.DigestPinned => "digest-pinned",
        ContainerImageUpdateReason.NoRepoDigest => "no-repo-digest",
        ContainerImageUpdateReason.NoImageReference => "no-image-reference",
        ContainerImageUpdateReason.RegistryNotFound => "registry-not-found",
        ContainerImageUpdateReason.RegistryUnauthorized => "registry-unauthorized",
        ContainerImageUpdateReason.RegistryRateLimited => "registry-rate-limited",
        ContainerImageUpdateReason.RegistryUnreachable => "registry-unreachable",
        ContainerImageUpdateReason.ProbeFailed => "probe-failed",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "未知的容器镜像更新原因"),
    };

    /// <summary>
    /// 文本 → 枚举（大小写与首尾空白不敏感）。
    /// </summary>
    /// <param name="text">文本形态。</param>
    /// <returns>原因。</returns>
    /// <exception cref="FormatException">文本不是已知的原因。</exception>
    public static ContainerImageUpdateReason Parse(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        return text.Trim().ToLowerInvariant() switch
        {
            "none" => ContainerImageUpdateReason.None,
            "digest-pinned" => ContainerImageUpdateReason.DigestPinned,
            "no-repo-digest" => ContainerImageUpdateReason.NoRepoDigest,
            "no-image-reference" => ContainerImageUpdateReason.NoImageReference,
            "registry-not-found" => ContainerImageUpdateReason.RegistryNotFound,
            "registry-unauthorized" => ContainerImageUpdateReason.RegistryUnauthorized,
            "registry-rate-limited" => ContainerImageUpdateReason.RegistryRateLimited,
            "registry-unreachable" => ContainerImageUpdateReason.RegistryUnreachable,
            "probe-failed" => ContainerImageUpdateReason.ProbeFailed,
            _ => throw new FormatException($"未知的容器镜像更新原因：{text}"),
        };
    }
}

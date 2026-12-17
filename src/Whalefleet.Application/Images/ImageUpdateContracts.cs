using Whalefleet.Core.Images;

namespace Whalefleet.Application.Images;

/// <summary>
/// 镜像自动更新策略（接口投影）。
/// </summary>
/// <param name="Id">策略主键。</param>
/// <param name="ImageReference">镜像引用（<c>仓库:标签</c>）。</param>
/// <param name="Mode">执行模式（<c>notify</c> / <c>auto</c>）。</param>
/// <param name="Enabled">是否启用。</param>
/// <param name="State">最近一次检查结论（<c>unknown</c> / <c>up-to-date</c> /
/// <c>update-available</c> / <c>applied</c> / <c>failed</c>）。</param>
/// <param name="BaselineDigest">基线摘要（上次确认过的远端摘要）。</param>
/// <param name="RemoteDigest">最近一次探测到的远端摘要。</param>
/// <param name="Message">结论说明（失败原因等）；可为空。</param>
/// <param name="LastCheckedAt">最近一次检查时间（UTC）。</param>
/// <param name="LastAppliedAt">最近一次自动应用成功时间（UTC）。</param>
public sealed record ImageUpdatePolicyDto(
    Guid Id,
    string ImageReference,
    string Mode,
    bool Enabled,
    string State,
    string? BaselineDigest,
    string? RemoteDigest,
    string? Message,
    DateTime? LastCheckedAt,
    DateTime? LastAppliedAt);

/// <summary>
/// 新增策略请求。
/// </summary>
public sealed record CreateImageUpdatePolicyRequest
{
    /// <summary>
    /// 镜像引用（<c>仓库:标签</c>）；省略标签时取 <c>latest</c>。
    /// </summary>
    public string? Reference { get; init; }

    /// <summary>
    /// 执行模式（<c>notify</c> / <c>auto</c>）；省略时取 <c>notify</c>。
    /// </summary>
    public string? Mode { get; init; }

    /// <summary>
    /// 是否启用；省略时启用。
    /// </summary>
    public bool? Enabled { get; init; }
}

/// <summary>
/// 修改策略请求（只改执行模式与启用状态）。
/// </summary>
/// <remarks>
/// <b>镜像引用不可改</b>：改引用等于换一条策略（历史结论、基线摘要全都失去意义）。
/// 界面上的正确做法是删掉旧的、新建一条，这样审计里能清楚看到「换过镜像」。
/// </remarks>
public sealed record UpdateImageUpdatePolicyRequest
{
    /// <summary>
    /// 策略主键。
    /// </summary>
    public Guid Id { get; init; }

    /// <summary>
    /// 执行模式；省略表示不改。
    /// </summary>
    public string? Mode { get; init; }

    /// <summary>
    /// 是否启用；省略表示不改。
    /// </summary>
    public bool? Enabled { get; init; }
}

/// <summary>
/// 删除策略请求。
/// </summary>
public sealed record RemoveImageUpdatePolicyRequest
{
    /// <summary>
    /// 策略主键。
    /// </summary>
    public Guid Id { get; init; }
}

/// <summary>
/// 立即检查某个策略的请求。
/// </summary>
public sealed record CheckImageUpdatePolicyRequest
{
    /// <summary>
    /// 策略主键。
    /// </summary>
    public Guid Id { get; init; }
}

/// <summary>
/// 立即检查的结果。
/// </summary>
/// <param name="Policy">检查后的策略（含最新结论）。</param>
/// <param name="RecreatedContainers">本次重建的容器数（仅自动模式可能大于 0）。</param>
public sealed record ImageUpdateCheckResult(
    ImageUpdatePolicyDto Policy,
    int RecreatedContainers);

/// <summary>
/// 一轮扫描的汇总。
/// </summary>
/// <param name="Checked">本轮检查的策略数。</param>
/// <param name="Updated">其中发现新版本的策略数。</param>
/// <param name="Applied">其中完成自动应用的策略数。</param>
/// <param name="Failed">其中检查失败的策略数。</param>
public sealed record ImageUpdateScanSummary(
    int Checked,
    int Updated,
    int Applied,
    int Failed);

/// <summary>
/// 要检查的容器。
/// </summary>
/// <param name="ContainerIds">
/// 要检查的容器 ID，每批最多 100 个；<see langword="null"/> 表示「检查这台主机上全部容器」。
/// </param>
/// <remarks>
/// <para><b>省略即全机</b>：界面上的「有 N 个容器有更新」是<b>主机级</b>口径，
/// 不是当前页、也不是当前筛选下的口径——用户切到第 3 页时数字就变，
/// 这个数字就没人敢信了。宁可让服务端把全机容器列一遍，
/// 也不让前端为了凑 ID 再拉一次完整列表。</para>
/// <para><b>全机口径同样按权限收窄</b>：服务端只列当前用户可见的容器，
/// 看不到的容器不会出现在结果里（也就不会泄露它们的存在）。</para>
/// </remarks>
public sealed record ProbeContainerImageUpdatesRequest(IReadOnlyList<string>? ContainerIds);

/// <summary>
/// 容器实际使用的镜像与远端标签的比较结果。
/// </summary>
/// <param name="ContainerId">容器 ID。</param>
/// <param name="State">
/// 结论，取值见 <see cref="ContainerImageUpdateState"/> 的文本形态
/// （<c>unchecked</c> / <c>current</c> / <c>available</c> / <c>undeterminable</c> / <c>failed</c>）。
/// </param>
/// <param name="ImageReference">容器用的镜像引用（仓库名 + 标签，或固定摘要）。</param>
/// <param name="LocalDigest">本地镜像的仓库摘要（<c>sha256:…</c>）。</param>
/// <param name="RemoteDigest">仓库里该标签当前的摘要（<c>sha256:…</c>）。</param>
/// <param name="Reason">
/// 无法判定 / 失败的具体原因，取值见 <see cref="ContainerImageUpdateReason"/> 的文本形态。
/// </param>
/// <param name="CheckedAt">本次检查的完成时刻（UTC）。</param>
/// <param name="ContainerName">容器名（无前导斜杠）；查不到时为 <see langword="null"/>。</param>
/// <param name="PublishedAt">
/// 仓库里这个标签当前指向的版本的发布时间（UTC）；查不到时为空。
/// </param>
/// <remarks>
/// <para><b>为什么不把原因并进状态</b>：「查不到」有五种完全不同的原因，
/// 处置方式也各不相同（改引用 / 配凭据 / 换网络 / 重试 / 看日志）。
/// 只有一个状态字段的话，界面只能统一显示「检查失败」，用户既不知道发生了什么，
/// 也不知道该做什么，于是这一列很快就没人看了。</para>
/// <para><b>发布时间是附注，不是结论</b>：它回答的是「仓库里那个版本是什么时候发布的」，
/// 而<b>拿不到它不影响「有没有更新」的判定</b>——因此这一项允许为空，
/// 空的时候界面不显示这一行，而不是显示成「未知」。</para>
/// </remarks>
public sealed record ContainerImageUpdateResult(
    string ContainerId,
    string State,
    string? ImageReference = null,
    string? LocalDigest = null,
    string? RemoteDigest = null,
    string? Reason = null,
    DateTime? CheckedAt = null,
    string? ContainerName = null,
    DateTime? PublishedAt = null);

/// <summary>
/// 要「拉取最新镜像并重建」的容器 ID，每批最多 100 个。
/// </summary>
/// <param name="ContainerIds">容器 ID 列表。</param>
public sealed record UpdateContainerImagesRequest(IReadOnlyList<string>? ContainerIds);

/// <summary>
/// 单个容器的「拉取并重建」结果。
/// </summary>
/// <param name="ContainerId">被处理的容器 ID。</param>
/// <param name="Name">容器名（失败时也要给——用户要靠名字在列表里找它）。</param>
/// <param name="Status">
/// 结果，取值 <c>updated</c>（已重建）/ <c>failed</c>（失败）/ <c>skipped</c>（跳过，原因见
/// <paramref name="Message"/>）。
/// </param>
/// <param name="Message">失败或跳过的原因（成功时为空）。</param>
/// <param name="NewContainerId">重建后的新容器 ID。</param>
/// <param name="ReplacedContainerId">
/// 让位保留的旧容器 ID（<c>whalefleet-replaced-…</c>）——那是回滚的后手。
/// </param>
/// <param name="Running">重建后的容器是否处于运行中。</param>
/// <remarks>
/// <b>为什么逐个给结果而不是整批一个状态</b>：一批容器里往往只有一个拉取失败
/// （比如那个仓库要认证）。整批报失败，用户得自己一个个试；整批报成功，
/// 剩下那个其实没更新的容器会被蒙在鼓里。
/// </remarks>
public sealed record ContainerImageUpdateApplyResult(
    string ContainerId,
    string Name,
    string Status,
    string? Message = null,
    string? NewContainerId = null,
    string? ReplacedContainerId = null,
    bool Running = false);

using Docker.DotNet;
using Docker.DotNet.Models;

using Microsoft.Extensions.Logging;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Realtime;
using Whalefleet.Application.Common;
using Whalefleet.Application.Containers;
using Whalefleet.Application.Docker;

namespace Whalefleet.Application.Images;

/// <summary>
/// 镜像用例（列表 / 详情 / 拉取 / 删除），对应 <c>/api/v1/hosts/{hostId}/images/*</c>。
/// </summary>
/// <remarks>
/// <para><b>为什么拉取要自己看进度消息</b>：Docker 拉取失败有两条路径。「镜像 / 仓库不存在」
/// 会让 SDK 抛异常（走 <c>DockerErrorTranslator</c> 的 1401 分支）；但「仓库不让你拉」「网络中断」
/// 则 <b>不抛异常</b>——HTTP 层仍然是 200，错误只在进度流里带一条 <c>error</c> 消息。
/// 只等 <c>await CreateImageAsync(...)</c> 返回的话，后一类会被报成「成功但什么也没拉到」，
/// 那比报错难查得多。因此 <c>PullCollector</c> 把进度消息当作<b>必须检查的数据源</b>，
/// 而不只是日志素材。</para>
/// <para><b>主机校验不在这里</b>：主机不存在（<c>1300</c>）与可见性（<c>1501</c>）由
/// Api 层的 <c>CurrentHostMiddleware</c> 在进入本服务前完成。</para>
/// <para><b>外部响应按可空处理</b>：SDK 模型把很多字段声明为非空，但它们的值来自另一个进程的 JSON。
/// 缺字段时抛 <see cref="NullReferenceException"/> 会被兜底成 <c>9999</c>/500，而这明明是「对端数据不全」，
/// 因此所有映射都按可空写，缺失就退化成空值而不是崩掉。</para>
/// <para><b>日志纪律</b>：只记主机标识、镜像引用与条数，<b>不</b>记镜像的 <c>ENV</c> / <c>LABEL</c>
/// （构建参数里常有令牌与密码——记进来等于把凭据写进日志文件）。</para>
/// <para><b>构建与推送在 <see cref="ImageBuildPushService"/></b>：本类只管「主机上已有的镜像」，
/// build / push 额外处理构建上下文流；拉取与推送共用仓库凭据解析接口。</para>
/// </remarks>
public sealed class ImageService
{
    /// <summary>
    /// 列表默认每页条数。
    /// </summary>
    private const int _defaultPageSize = 20;

    /// <summary>
    /// 列表每页条数上限。
    /// </summary>
    /// <remarks>
    /// 上限用于挡住「pageSize=100000」这种把整台宿主机镜像一次吐出去的要求，避免响应体失控。
    /// </remarks>
    private const int _maxPageSize = 100;

    /// <summary>
    /// 删除响应里表示「镜像本体被删除」的键。
    /// </summary>
    private const string _deletedKey = "Deleted";

    /// <summary>
    /// 删除响应里表示「标签被解绑」的键。
    /// </summary>
    private const string _untaggedKey = "Untagged";

    private readonly IDockerHostAccessor _accessor;
    private readonly ContainerAuthorizationService _authorization;
    private readonly IRepositoryCredentialResolver _credentials;
    private readonly ILogger<ImageService> _logger;
    private readonly IOperationProgressPublisher? _progressPublisher;

    /// <summary>
    /// 初始化镜像用例。
    /// </summary>
    /// <param name="accessor">主机访问器（解析主机并取得 Docker 客户端）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="authorization">容器授权服务（镜像写操作的授权判定）。</param>
    /// <param name="credentials">仓库凭据解析器。</param>
    /// <param name="progressPublisher">进度发布器（0.5.0）；为 <see langword="null"/> 时不推实时进度。</param>
    /// <exception cref="ArgumentNullException">任一依赖为 <see langword="null"/>。</exception>
    public ImageService(
        IDockerHostAccessor accessor,
        ContainerAuthorizationService authorization,
        ILogger<ImageService> logger,
        IRepositoryCredentialResolver credentials,
        IOperationProgressPublisher? progressPublisher = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(logger);

        ArgumentNullException.ThrowIfNull(credentials);
        _accessor = accessor;
        _authorization = authorization;
        _credentials = credentials;
        _logger = logger;
        _progressPublisher = progressPublisher;
    }

    /// <summary>
    /// 列出主机上的本地镜像。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">查询请求（是否含中间层、搜索、分页）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>当前页数据与总数。</returns>
    /// <exception cref="BusinessException">
    /// 主机不可达（<c>1301</c>）、已停用（<c>1302</c>）、Docker 调用失败（<c>1402</c>）或超时（<c>1403</c>）。
    /// </exception>
    public async Task<ImageListResult> ListAsync(
        string hostId,
        ListImagesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);
        var all = request.All ?? false;

        var images = await DockerErrorTranslator.ExecuteAsync(
            () => client.Images.ListImagesAsync(new ImagesListParameters { All = all }, cancellationToken),
            "镜像列表",
            cancellationToken).ConfigureAwait(false);

        // 顺序沿用守护进程的返回顺序（创建时间降序）：它是稳定的，额外重排只会让「翻页时看到的
        // 东西变了」更难解释。客户端**显式**指定排序字段时才重排——那时顺序是用户要的，
        // 反而要说明白是客户端排的；没指定时保持原样。
        var filtered = Sort(Filter(images, request.Search), request.SortBy, request.SortDir);

        var pageIndex = request.Unpaged ? 0 : Math.Max(request.PageIndex ?? 0, 0);
        var pageSize = request.Unpaged
            ? filtered.Count
            : Math.Clamp(request.PageSize ?? _defaultPageSize, 1, _maxPageSize);

        _logger.LogDebug(
            "主机 {HostId} 镜像列表：共 {Total} 个（含中间层={All}，搜索={Search}，排序={SortBy}/{SortDir}），返回第 {PageIndex} 页（每页 {PageSize}）",
            hostId,
            filtered.Count,
            all,
            String.IsNullOrWhiteSpace(request.Search) ? "无" : request.Search.Trim(),
            request.SortBy ?? "默认",
            request.SortDir ?? "desc",
            pageIndex,
            pageSize);

        return new ImageListResult(
            [.. filtered.Skip(pageIndex * pageSize).Take(pageSize).Select(MapSummary)],
            filtered.Count,
            pageIndex,
            pageSize);
    }

    /// <summary>
    /// 查询镜像详情。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">查询请求（镜像标识）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>镜像详情投影。</returns>
    /// <exception cref="BusinessException">
    /// 镜像标识为空（<c>1000</c>）、镜像不存在（<c>1401</c>）、主机不可达（<c>1301</c>）或 Docker 调用失败（<c>1402</c>）。
    /// </exception>
    public async Task<ImageDetail> InspectAsync(
        string hostId,
        InspectImageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var imageId = RequireImageId(request.ImageId);
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        var image = await DockerErrorTranslator.ExecuteAsync(
            () => client.Images.InspectImageAsync(imageId, cancellationToken),
            $"镜像 {imageId}",
            cancellationToken).ConfigureAwait(false);

        _logger.LogDebug("主机 {HostId} 查询镜像 {ImageId} 详情", hostId, imageId);

        return MapDetail(image);
    }

    /// <summary>
    /// 拉取镜像（一次性等待完成，不做实时进度推送）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">拉取请求（仓库名、标签、平台）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>拉取后的镜像 ID、大小与标签。</returns>
    /// <exception cref="BusinessException">
    /// 字段非法（<c>1000</c>）、拉取失败（<c>1402</c>，消息里带守护进程给的原因）、
    /// 主机不可达（<c>1301</c>）或超时（<c>1403</c>）。
    /// </exception>
    /// <remarks>
    /// <b>实时进度推到 0.4.0</b>：这里只把进度写进日志，客户端在响应回来之前只能转圈。
    /// 那时连同列表页与详情页一起改用 SignalR 推送。
    /// </remarks>
    public async Task<ImagePullResult> PullAsync(
        string hostId,
        PullImageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var (image, tag) = ResolveImageReference(request.Image, request.Tag);
        var reference = $"{image}:{tag}";
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        var parameters = new ImagesCreateParameters
        {
            FromImage = image,
            Tag = tag,
            Platform = String.IsNullOrWhiteSpace(request.Platform) ? null : request.Platform.Trim(),
        };

        var collector = new PullCollector(_logger, hostId, reference, _progressPublisher, request.ProgressToken);

        _logger.LogInformation("开始拉取镜像 {Reference}", reference);

        var credential = await _credentials.ResolveCredentialAsync(
            ImageReference.ExtractServerAddress(image), cancellationToken).ConfigureAwait(false);
        var authConfig = credential is null ? null : new AuthConfig
        {
            Username = credential.Username,
            Password = credential.Password,
            ServerAddress = credential.ServerAddress,
        };

        await DockerErrorTranslator.ExecuteAsync(
            () => client.Images.CreateImageAsync(parameters, authConfig, collector, cancellationToken),
            $"拉取镜像 {reference}",
            cancellationToken).ConfigureAwait(false);

        // 必须查进度消息：Docker 拉取失败有两类，HTTP 层都可能不是失败——
        // 「镜像 / 仓库不存在」由 SDK 抛异常（走翻译器的 1401），
        // 而「仓库不让你拉」「网络中断」只在进度流里带一条 error，SDK 毫不知情。
        // 不检查这一条，后一类就会被报成「成功但什么也没拉到」。
        try
        {
            collector.ThrowIfFailed();
        }
        catch (BusinessException exception)
        {
            await this.PublishTerminalAsync(
                request.ProgressToken,
                "pull",
                percent: null,
                status: "拉取失败",
                error: exception.Message).ConfigureAwait(false);

            throw;
        }

        // 验收标准要求「返回镜像 ID 与大小」：这两项只能从 inspect 拿。这次 inspect 顺带确认
        // 镜像确实落盘了（拉取流结束不等于所有层都写完了）。
        var inspected = await DockerErrorTranslator.ExecuteAsync(
            () => client.Images.InspectImageAsync(reference, cancellationToken),
            $"镜像 {reference}",
            cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "拉取镜像 {Reference} 完成：{ImageId}，{Size} 字节（{Layers} 层）",
            reference,
            inspected.ID,
            inspected.Size,
            collector.LayerCount);

        // 终态推送（0.5.0）：界面靠它把进度条收尾，而不是停在某个中间值。
        await this.PublishTerminalAsync(
            request.ProgressToken,
            "pull",
            percent: 100,
            status: "拉取完成",
            error: null).ConfigureAwait(false);

        return new ImagePullResult(
            inspected.ID,
            reference,
            inspected.Size,
            MapReferences(inspected.RepoTags));
    }

    /// <summary>
    /// 推送一个终态进度（完成或失败）。
    /// </summary>
    /// <param name="progressToken">进度令牌。</param>
    /// <param name="operation">操作类型。</param>
    /// <param name="percent">总体百分比。</param>
    /// <param name="status">状态文案。</param>
    /// <param name="error">失败原因；成功时为 <see langword="null"/>。</param>
    /// <returns>表示异步操作的任务。</returns>
    private async Task PublishTerminalAsync(
        string? progressToken,
        string operation,
        double? percent,
        string status,
        string? error)
    {
        if (_progressPublisher is null || String.IsNullOrWhiteSpace(progressToken))
        {
            return;
        }

        var progress = new Abstractions.Realtime.OperationProgress(
            progressToken,
            operation,
            percent,
            status,
            Done: error is null,
            Error: error);

        await _progressPublisher.PublishAsync(progress).ConfigureAwait(false);
    }

    /// <summary>
    /// 删除本地镜像。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">删除请求（镜像标识、是否强制）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>被解绑的标签与被删除的镜像 ID。</returns>
    /// <exception cref="BusinessException">
    /// 镜像标识为空（<c>1000</c>）、镜像不存在（<c>1401</c>）、
    /// 被容器引用或存在子镜像（<c>1404</c>）或 Docker 调用失败（<c>1402</c>）。
    /// </exception>
    /// <remarks>
    /// <b>永远不传 <c>NoPrune</c></b>：那会连带删掉所有未被引用的父层镜像，而本项目没有暴露任何
    /// 「清理悬空层」的入口——删镜像顺手清了别的镜像是不可预期的数据损失。
    /// </remarks>
    public async Task<ImageRemovedResult> RemoveAsync(
        string hostId,
        RemoveImageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var imageId = RequireImageId(request.ImageId);
        await _authorization
            .EnsureRelatedAsync(hostId, "image", request.ImageId ?? String.Empty, cancellationToken)
            .ConfigureAwait(false);
        var force = request.Force ?? false;
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        return await this.RemoveAsync(client, imageId, force, hostId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 批量删除镜像（逐条汇报失败，**部分成功也算成功**）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">批量删除请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>汇总结果（不含每张镜像解绑了哪些标签——批量场景下逐条标签明细会让响应体失控）。</returns>
    /// <exception cref="BusinessException">
    /// 主机不可达（<c>1301</c>）或已停用（<c>1302</c>）；列表为空 / 超限时 <c>1000</c>。
    /// </exception>
    /// <remarks>
    /// <para><b>与容器批量删除同一套骨架</b>：客户端取一次、串行、逐条收失败。
    /// 两处的差异只有镜像的删除需要解析响应（解绑了哪些标签），
    /// 而那个明细在批量场景下价值不大——用户能看见的只有列表刷新后的结果。</para>
    /// <para><b>为什么仍然串行</b>：镜像删除会连带解绑标签并更新引用计数，
    /// 并发时同一个基础镜像可能被两个条目同时处理，失败原因将无法解释。</para>
    /// </remarks>
    public async Task<BatchOperationResult> BatchRemoveAsync(
        string hostId,
        BatchRemoveImagesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var imageIds = BatchRequest.NormalizeIds(request.ImageIds, nameof(request.ImageIds));
        var force = request.Force ?? false;

        // 放在循环外：主机不可达是整批的失败，逐条汇报「100 个都失败了」对用户毫无帮助
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        var failures = new List<BatchOperationFailure>();

        foreach (var imageId in imageIds)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await _authorization
                    .EnsureRelatedAsync(hostId, "image", imageId, cancellationToken)
                    .ConfigureAwait(false);
                await this.RemoveAsync(client, imageId, force, hostId, cancellationToken).ConfigureAwait(false);
            }
            catch (BusinessException exception)
            {
                failures.Add(new BatchOperationFailure(imageId, exception.Code, exception.Message));
            }
        }

        if (failures.Count > 0)
        {
            _logger.LogWarning(
                "主机 {HostId} 批量删除镜像：成功 {Succeeded}/{Requested}，失败 {Failed} 条（强制={Force}）",
                hostId,
                imageIds.Count - failures.Count,
                imageIds.Count,
                failures.Count,
                force);
        }
        else
        {
            _logger.LogInformation(
                "主机 {HostId} 批量删除镜像：全部 {Count} 个成功（强制={Force}）",
                hostId,
                imageIds.Count,
                force);
        }

        return new BatchOperationResult(imageIds.Count, imageIds.Count - failures.Count, failures);
    }

    /// <summary>
    /// 清理未被使用的镜像（对应 <c>docker image prune</c>）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">清理请求（是否只清悬空镜像、标签过滤）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>被删除的镜像清单与回收的字节数。</returns>
    /// <exception cref="BusinessException">
    /// 标签过滤表达式非法（<c>1000</c>）、主机不可达（<c>1301</c>）、已停用（<c>1302</c>）、
    /// 已有清理在进行（<c>1404</c>）或 Docker 调用失败（<c>1402</c>）。
    /// </exception>
    /// <remarks>
    /// <para><b>「删哪些」由守护进程决定</b>：请求里没有镜像清单，
    /// 它按自己的引用计数挑出「没有被任何容器使用」的镜像。
    /// 界面负责在动手之前把候选清单展示给人看——那份清单来自
    /// <c>GET /system/df</c>，是<b>预览</b>；本方法返回的是<b>实际结果</b>，
    /// 两者可能不同（守护进程还会跳过带挂载选项的条目等）。</para>
    /// <para><b><c>dangling</c> 的语义是「不止悬空」而不是「只要非悬空」</b>：
    /// 守护进程读到的 <c>dangling=false</c> 表示「连未被使用的镜像也清理」
    /// （等价于 <c>docker image prune -a</c>）。写成「只要非悬空」会让用户
    /// 以为只会删掉无标签的那一批。</para>
    /// </remarks>
    public async Task<PruneResult> PruneAsync(
        string hostId,
        PruneImagesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);
        await _authorization.EnsureUnrestrictedAsync(hostId, "image.write", cancellationToken).ConfigureAwait(false);

        var label = PruneFilter.NormalizeLabel(request.Label);
        var danglingOnly = request.DanglingOnly ?? true;
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        var entries = new List<(string Key, string Value)>
        {
            ("dangling", danglingOnly ? "true" : "false"),
        };

        if (label is not null)
        {
            entries.Add(("label", label));
        }

        var response = await DockerPrune.ExecuteAsync(
            () => client.Images.PruneImagesAsync(
                new ImagesPruneParameters { Filters = PruneFilter.Build([.. entries]) },
                cancellationToken),
            "镜像清理",
            cancellationToken).ConfigureAwait(false);

        var deleted = MapPrunedImages(response.ImagesDeleted);

        _logger.LogInformation(
            "主机 {HostId} 清理镜像：删除 {DeletedCount} 个，回收 {ReclaimedBytes} 字节（仅悬空={DanglingOnly}，标签过滤={Label}）",
            hostId,
            deleted.Count,
            response.SpaceReclaimed,
            danglingOnly,
            label ?? "无");

        return new PruneResult(deleted, (long)response.SpaceReclaimed);
    }

    /// <summary>
    /// 把守护进程返回的清理条目映射成可读标识。
    /// </summary>
    /// <param name="responses">守护进程返回的条目（可能为 <see langword="null"/>）。</param>
    /// <returns>镜像标签或镜像 ID 列表。</returns>
    /// <remarks>
    /// <b>优先给标签</b>：镜像 ID 是 <c>sha256:…</c>，对用户没有意义；
    /// 而悬空镜像本来就没有标签，只能退回 ID。
    /// </remarks>
    private static List<string> MapPrunedImages(IList<ImageDeleteResponse>? responses)
    {
        if (responses is not { Count: > 0 })
        {
            return [];
        }

        var deleted = new List<string>(responses.Count);

        foreach (var response in responses)
        {
            var untagged = response?.Untagged;

            if (!String.IsNullOrWhiteSpace(untagged) && !String.Equals(untagged, "<none>", StringComparison.Ordinal))
            {
                deleted.Add(untagged);
                continue;
            }

            var imageId = response?.Deleted;

            if (!String.IsNullOrWhiteSpace(imageId))
            {
                deleted.Add(imageId);
            }
        }

        return deleted;
    }

    /// <summary>
    /// 用已有客户端删除单个镜像（单条与批量端点共用）。
    /// </summary>
    /// <param name="client">该主机的 Docker 客户端。</param>
    /// <param name="imageId">镜像标识。</param>
    /// <param name="force">是否强制删除。</param>
    /// <param name="hostId">主机标识（仅用于日志）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>被解绑的标签与被删除的镜像 ID。</returns>
    private async Task<ImageRemovedResult> RemoveAsync(
        IDockerClient client,
        string imageId,
        bool force,
        string hostId,
        CancellationToken cancellationToken)
    {
        var responses = await DockerErrorTranslator.ExecuteAsync(
            () => client.Images.DeleteImageAsync(
                imageId,
                new ImageDeleteParameters { Force = force, NoPrune = false },
                cancellationToken),
            $"镜像 {imageId}",
            cancellationToken).ConfigureAwait(false);

        // 守护进程对每条处理结果各回一个字典：键是 "deleted" 或 "untagged"，值是对应的 ID / 标签。
        var deleted = Extract(responses, _deletedKey);
        var untagged = Extract(responses, _untaggedKey);

        _logger.LogInformation(
            "主机 {HostId} 删除镜像 {ImageId}（强制={Force}）：解绑 {UntaggedCount} 个标签，删除 {DeletedCount} 个镜像",
            hostId,
            imageId,
            force,
            untagged.Length,
            deleted.Length);

        return new ImageRemovedResult(untagged, deleted);
    }

    /// <summary>
    /// 从删除响应里取出某个键对应的全部值。
    /// </summary>
    /// <param name="responses">守护进程返回的字典列表。</param>
    /// <param name="key">目标键（<c>Deleted</c> 或 <c>Untagged</c>）。</param>
    /// <returns>该键出现过的全部值。</returns>
    /// <remarks>
    /// ⚠️ 键名是<b>首字母大写</b>的 <c>Deleted</c> / <c>Untagged</c>（SDK 的 JSON 反序列化保留原样）。
    /// 按小写匹配不会报错，只会静默得到空列表——于是「删掉了」看起来像「什么也没发生」。
    /// </remarks>
    private static string[] Extract(IList<IDictionary<string, string>> responses, string key) =>
        [.. responses
            .Where(response => response.ContainsKey(key))
            .Select(response => response[key])
            .Where(value => !String.IsNullOrWhiteSpace(value))];

    /// <summary>
    /// 按搜索关键字过滤镜像。
    /// </summary>
    /// <param name="images">全部镜像。</param>
    /// <param name="search">搜索关键字；为空时原样返回。</param>
    /// <returns>命中的镜像。</returns>
    private static IReadOnlyList<ImagesListResponse> Filter(
        IList<ImagesListResponse> images,
        string? search)
    {
        if (String.IsNullOrWhiteSpace(search))
        {
            return [.. images];
        }

        var keyword = search.Trim();

        return
        [
            .. images.Where(image =>
                Contains(image.ID, keyword)
                || image.RepoTags?.Any(tag => Contains(tag, keyword)) == true
                || image.RepoDigests?.Any(digest => Contains(digest, keyword)) == true),
        ];
    }

    /// <summary>
    /// 按请求指定的字段排序。
    /// </summary>
    /// <param name="images">过滤后的镜像。</param>
    /// <param name="sortBy">排序字段（见 <see cref="ImageSortField"/>）；为空表示不排序。</param>
    /// <param name="sortDir">排序方向；<c>asc</c> 为升序，其余按降序。</param>
    /// <returns>排序后的镜像；未指定字段时原样返回。</returns>
    /// <remarks>
    /// <b>同值项用镜像 ID 兜底排序</b>：只看创建时间时，一批 <c>docker import</c> 进来的镜像
    /// 时间戳常常完全相同，而 <see cref="List{T}"/> 是不稳定排序——同样两个镜像，
    /// 翻到第二页可能出现在不同位置，用户会以为有镜像凭空消失了。
    /// ID 唯一，拿它当次级键能让顺序可复现。
    /// <br/>
    /// <b>仓库名取首个标签</b>：悬空镜像（无标签）的 <c>RepoTags</c> 为空，
    /// 直接取 <c>[0]</c> 会抛 <see cref="ArgumentOutOfRangeException"/>。
    /// 空列表按空串参与比较——空串在序数比较下小于任何非空串，
    /// 因此悬空镜像排在**前面**（升序）/ **后面**（降序）。
    /// 这与 mock 处理器（<c>image.repoTags[0] ?? ''</c>）一致；
    /// 抛异常则不是。
    /// </remarks>
    private static IReadOnlyList<ImagesListResponse> Sort(
        IReadOnlyList<ImagesListResponse> images,
        string? sortBy,
        string? sortDir)
    {
        if (String.IsNullOrWhiteSpace(sortBy))
        {
            return images;
        }

        var field = sortBy.Trim();
        var descending = !String.Equals(sortDir?.Trim(), "asc", StringComparison.OrdinalIgnoreCase);

        // 排序键 + 次级键（ID）一起比，比"先 OrderBy 再 ThenBy"少一趟枚举
        Comparison<ImagesListResponse> comparison = field switch
        {
            ImageSortField.Repository => (x, y) =>
                Compare(RepositoryKey(x), RepositoryKey(y)),
            ImageSortField.Size => (x, y) => x.Size.CompareTo(y.Size),
            ImageSortField.UsedBy => (x, y) => CountUsedBy(x).CompareTo(CountUsedBy(y)),
            // 默认分支（含未知的未来字段）：退回创建时间，而不是拒绝请求
            _ => (x, y) => CreatedKey(x).CompareTo(CreatedKey(y)),
        };

        var sorted = images
            .Select((image, index) => (Image: image, Index: index))
            .ToList();

        sorted.Sort((x, y) =>
        {
            var result = descending ? comparison(y.Image, x.Image) : comparison(x.Image, y.Image);

            // 主键有差异时**必须返回主键的比较结果**——否则排序字段会被彻底忽略，
            // 顺序退化成「按 ID 排」（症状：按仓库名排序，界面看起来却像按 ID 排）。
            if (result != 0)
            {
                return result;
            }

            // 同值时用 ID 兜底，保证顺序稳定；ID 也相同（理论上不会）时回退到原下标
            var byId = String.CompareOrdinal(x.Image.ID ?? String.Empty, y.Image.ID ?? String.Empty);

            return byId != 0 ? byId : x.Index.CompareTo(y.Index);
        });

        return [.. sorted.Select(item => item.Image)];
    }

    /// <summary>
    /// 仓库名排序键：取首个标签，悬空镜像（无标签）用空串。
    /// </summary>
    private static string RepositoryKey(ImagesListResponse image) =>
        image.RepoTags?.FirstOrDefault() ?? String.Empty;

    /// <summary>
    /// 创建时间排序键。SDK 的 <c>Created</c> 是非空值类型，直接取用。
    /// </summary>
    private static DateTime CreatedKey(ImagesListResponse image) => image.Created;

    /// <summary>
    /// 被引用容器数：取容器计数，未提供时按 0。
    /// </summary>
    private static long CountUsedBy(ImagesListResponse image) => image.Containers;

    /// <summary>
    /// 字符串比较：按序数比较，避免受当前区域设置影响（大小写排序会随系统语言变化）。
    /// </summary>
    private static int Compare(string? x, string? y) =>
        String.CompareOrdinal(x ?? String.Empty, y ?? String.Empty);

    /// <summary>
    /// 给镜像打标签（对应 <c>docker tag</c>）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">打标签请求（源镜像、目标仓库、目标标签）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>镜像 ID、新引用与该镜像上的全部标签。</returns>
    /// <exception cref="BusinessException">
    /// 字段为空（<c>1000</c>）、源镜像不存在（<c>1401</c>）、
    /// 主机不可达（<c>1301</c>）或 Docker 调用失败（<c>1402</c>）。
    /// </exception>
    /// <remarks>
    /// <para><b>tag 不复制镜像</b>：只是给同一个镜像 ID 再加一个引用，因此磁盘占用不变。
    /// 反过来说，删掉新标签时镜像本体仍在（只要还有别的标签指向它）——
    /// 这一点会随 <see cref="ImageRemovedResult"/> 一起返回给前端。</para>
    /// <para><b>为什么要 inspect 一次</b>：<c>TagImageAsync</c> 没有返回值（只回 201），
    /// 而调用方需要知道「新标签确实落在哪个镜像 ID 上」才能刷新列表。</para>
    /// </remarks>
    public async Task<ImageTaggedResult> TagAsync(
        string hostId,
        TagImageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var imageId = RequireImageId(request.ImageId);

        // 目标仓库必须**不含标签**：Docker 的 API 要的就是纯仓库名，
        // 而用户很可能照着「源镜像」那一栏把 nginx:1.27 整个粘了进来。
        // 与 create 里的处理一致——本地拒掉并说清该改哪个字段，比拼成 nginx:1.27:alpine 好。
        var repository = RequireImageId(request.Repository);

        if (HasTag(repository))
        {
            throw BusinessException.Validation(
                $"repository 不能包含标签（当前 {repository}）。请只填仓库名，标签放到 tag 字段");
        }

        var tag = RequireTag(request.Tag);

        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        // 先 inspect 一次确认源镜像在：直接打标签时守护进程对不存在的镜像只回一句
        // 「No such image」，经翻译器会落到兜底的 1402/500——
        // 而「镜像没拉过」是可预期状态，应当是 1401。
        var source = await DockerErrorTranslator.ExecuteAsync(
            () => client.Images.InspectImageAsync(imageId, cancellationToken),
            $"镜像 {imageId}",
            cancellationToken).ConfigureAwait(false);

        var parameters = new ImageTagParameters { RepositoryName = repository, Tag = tag };

        await DockerErrorTranslator.ExecuteAsync(
            () => client.Images.TagImageAsync(imageId, parameters, cancellationToken),
            $"镜像 {imageId}",
            cancellationToken).ConfigureAwait(false);

        var reference = $"{repository}:{tag}";

        // 再 inspect 一次拿标签全貌：打标签之后那个镜像 ID 上的引用集合变了，
        // 而前端要把行更新成「同一镜像的另一个标签」，需要拿到完整的标签列表。
        var tagged = await DockerErrorTranslator.ExecuteAsync(
            () => client.Images.InspectImageAsync(reference, cancellationToken),
            $"镜像 {reference}",
            cancellationToken).ConfigureAwait(false);

        var repoTags = MapReferences(tagged.RepoTags);

        _logger.LogInformation(
            "主机 {HostId} 给镜像 {ImageId} 打标签 {Reference}（该镜像现有 {TagCount} 个标签）",
            hostId,
            source.ID,
            reference,
            repoTags.Count);

        return new ImageTaggedResult(source.ID, reference, repoTags);
    }

    /// <summary>
    /// 校验镜像标识必填。
    /// </summary>
    /// <param name="imageId">请求里的镜像标识。</param>
    /// <returns>去空白后的镜像标识。</returns>
    /// <exception cref="BusinessException">为空时抛 <c>1000</c>。</exception>
    /// <remarks>
    /// 声明为 <c>internal</c> 而非 <c>private</c>：<see cref="ImageBuildPushService"/> 校验构建标签时
    /// 走的是同一套规则，两处各写一份必然漂移。
    /// </remarks>
    internal static string RequireImageId(string? imageId) =>
        String.IsNullOrWhiteSpace(imageId)
            ? throw new BusinessException(ErrorCodes.ValidationFailed, "imageId 不能为空")
            : imageId.Trim();

    /// <summary>
    /// 校验并归一化目标标签。
    /// </summary>
    /// <param name="tag">请求里的标签。</param>
    /// <returns>去空白后的标签；省略时为 <c>latest</c>。</returns>
    /// <exception cref="BusinessException">
    /// 标签含 Docker 不允许的字符（<c>1000</c>）。
    /// </exception>
    /// <remarks>
    /// <b>空串与省略一样取 <c>latest</c></b>：与 <c>pull</c> 端点保持一致。
    /// 「同一个概念在两个端点上有两种含义」比「悄悄给默认值」更难排查——
    /// 前者至少是稳定的，而前端传空串往往是因为用户把输入框清空了，
    /// 这与「没填过」无法区分。
    /// <br/>
    /// <b>字符集来自 Docker 的标签文法</b>：首字符必须是字母或下划线，
    /// 其后可以是字母、数字、下划线、点与连字符，最大 128 字符。
    /// 斜杠是<b>不允许</b>的——路径分隔属于仓库名部分，写进 tag 会被守护进程拒绝，
    /// 而那句报错完全看不出是哪个字符的问题。
    /// </remarks>
    private static string RequireTag(string? tag)
    {
        if (String.IsNullOrWhiteSpace(tag))
        {
            return _defaultTag;
        }

        var trimmed = tag.Trim();

        var isValid = (Char.IsAsciiLetter(trimmed[0]) || trimmed[0] == '_')
            && trimmed.Length <= _maxTagLength
            && trimmed.All(c => Char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');

        return isValid
            ? trimmed
            : throw BusinessException.Validation(
                $"tag「{trimmed}」非法：必须以字母或下划线开头，其后只能是字母、数字与 _ . -，且不超过 {_maxTagLength} 个字符（斜杠属于仓库名，不能写在 tag 里）");
    }

    /// <summary>
    /// 标签默认值：省略时等同 <c>docker tag … :latest</c>。
    /// </summary>
    private const string _defaultTag = "latest";

    /// <summary>
    /// 标签长度上限（Docker 的文法上限）。
    /// </summary>
    private const int _maxTagLength = 128;

    /// <summary>
    /// 把「仓库名 + 标签」解析成完整的镜像引用。
    /// </summary>
    /// <param name="image">请求里的仓库名。</param>
    /// <param name="tag">请求里的标签。</param>
    /// <returns>去空白后的仓库名与标签。</returns>
    /// <exception cref="BusinessException">
    /// 仓库名为空（<c>1000</c>），或仓库名已含标签而同时又传了标签（<c>1000</c>）。
    /// </exception>
    /// <remarks>
    /// <b>为什么「已含标签又传标签」要报错</b>：Docker 会把 <c>nginx:1.27</c> 加 <c>alpine</c>
    /// 拼成 <c>nginx:1.27:alpine</c>（并拉到一个谁都没要求过的镜像）。静默接受会让用户拿到
    /// 一个「和请求长得不一样」的镜像，而真正想要的镜像并没有被拉下来。
    /// </remarks>
    private static (string Image, string Tag) ResolveImageReference(string? image, string? tag)
    {
        var name = RequireImageId(image).TrimEnd(':');
        var requestedTag = String.IsNullOrWhiteSpace(tag) ? null : tag.Trim();

        if (!HasTag(name))
        {
            return (name, requestedTag ?? "latest");
        }

        return requestedTag is null
            ? (name, "latest")
            : throw new BusinessException(
                ErrorCodes.ValidationFailed,
                $"image 已含标签（{name}），不能再单独传 tag（{requestedTag}）。请只保留其中一种写法");
    }

    /// <summary>
    /// 判断仓库名里是否带标签。
    /// </summary>
    /// <param name="name">仓库名（如 <c>nginx</c> / <c>nginx:1.27</c> / <c>registry:5000/app</c>）。</param>
    /// <returns>带标签返回 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>判据是「冒号是否在最后一个斜杠之后」</b>，与 Docker 自己的一致：端口号必须出现在
    /// 仓库路径<b>之前</b>（<c>registry:5000/app</c>），因此 <c>registry:5000/app</c> 的冒号在斜杠左边，
    /// 是端口；而 <c>nginx:1.27</c> 没有斜杠，冒号在斜杠「之后」（即 -1），是标签。
    /// <para>⚠️ <b>不能用「冒号后是不是纯数字」来判断</b>：标签名允许纯数字（<c>nginx:1</c> 合法），
    /// 那种规则会把 <c>nginx:1.27</c> 误判成「带端口的仓库」，再拼上一个 tag 就成了
    /// <c>nginx:1.27:alpine</c>——一个谁都没要求过的镜像。</para>
    /// </remarks>
    private static bool HasTag(string name)
    {
        var colon = name.LastIndexOf(':');

        return colon > name.LastIndexOf('/');
    }

    /// <summary>
    /// 不区分大小写的包含判断。
    /// </summary>
    /// <param name="haystack">被搜索的文本（可能为 <see langword="null"/>）。</param>
    /// <param name="needle">搜索关键字。</param>
    /// <returns>包含时返回 <see langword="true"/>。</returns>
    private static bool Contains(string? haystack, string needle) =>
        haystack?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// 过滤掉 Docker 的 <c>&lt;none&gt;</c> 占位标签。
    /// </summary>
    /// <param name="references">SDK 返回的引用列表。</param>
    /// <returns>去占位、去重后的引用列表。</returns>
    /// <remarks>
    /// Docker 用 <c>&lt;none&gt;</c> 占位表示「这个镜像没有标签」（构建中间层就是这种）。
    /// 原样返回会让界面上出现一行叫「&lt;none&gt;:&lt;none&gt;」的镜像；过滤后它只是空列表，
    /// 界面可以显示成「&lt;none&gt;」并仍允许按 ID 操作。
    /// <br/>
    /// 声明为 <c>internal</c>：<see cref="ImageBuildPushService"/> 在推送前也用它过滤掉
    /// <c>&lt;none&gt;</c> 占位标签，否则会把「悬空镜像」误判成「有标签」。
    /// </remarks>
    internal static IReadOnlyList<string> MapReferences(IList<string>? references) =>
        references is null
            ? []
            : [.. references
                .Where(reference => !global::System.String.IsNullOrWhiteSpace(reference)
                    && !reference.Contains("<none>", StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// 把列表项投影成对外结构。
    /// </summary>
    /// <param name="source">SDK 镜像项。</param>
    /// <returns>列表项投影。</returns>
    private static ImageSummary MapSummary(ImagesListResponse source) => new(
        Id: source.ID,
        RepoTags: MapReferences(source.RepoTags),
        RepoDigests: MapReferences(source.RepoDigests),
        Created: ToUtc(source.Created),
        Size: source.Size,
        SharedSize: source.SharedSize,
        ContainerCount: source.Containers);

    /// <summary>
    /// 把 inspect 结果投影成对外结构。
    /// </summary>
    /// <param name="source">SDK 详情。</param>
    /// <returns>详情投影。</returns>
    private static ImageDetail MapDetail(ImageInspectResponse source)
    {
        var config = source.Config;

        return new ImageDetail(
            Id: source.ID,
            RepoTags: MapReferences(source.RepoTags),
            RepoDigests: MapReferences(source.RepoDigests),
            Created: ToUtc(source.Created),
            Size: source.Size,
            Architecture: source.Architecture ?? String.Empty,
            Os: source.Os ?? String.Empty,
            OsVersion: source.OsVersion ?? String.Empty,
            Author: source.Author ?? String.Empty,
            Comment: source.Comment ?? String.Empty,
            Env: config?.Env is null ? [] : [.. config.Env],
            Cmd: config?.Cmd is null ? [] : [.. config.Cmd],
            Entrypoint: config?.Entrypoint is null ? [] : [.. config.Entrypoint],
            ExposedPorts: MapKeys(config?.ExposedPorts),
            Volumes: MapKeys(config?.Volumes),
            Labels: MapLabels(config?.Labels),
            WorkingDir: config?.WorkingDir ?? String.Empty,
            LayerCount: source.RootFS?.Layers?.Count ?? 0);
    }

    /// <summary>
    /// 取字典的键（Docker 的 <c>EXPOSE</c> / <c>VOLUME</c> 值是空的，只有关键有信息）。
    /// </summary>
    /// <param name="source">SDK 字典（值为 <see cref="EmptyStruct"/>）。</param>
    /// <returns>键列表；无内容时为空列表。</returns>
    private static IReadOnlyList<string> MapKeys(IDictionary<string, EmptyStruct>? source) =>
        source is null ? [] : [.. source.Keys];

    /// <summary>
    /// 复制标签字典。
    /// </summary>
    /// <param name="source">SDK 标签字典。</param>
    /// <returns>标签字典；无内容时为空字典。</returns>
    private static Dictionary<string, string> MapLabels(IDictionary<string, string>? source) =>
        source is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(source, StringComparer.Ordinal);

    /// <summary>
    /// 把 SDK 的 <see cref="DateTime"/> 统一成 UTC 时刻。
    /// </summary>
    /// <param name="value">SDK 解析出的时间（inspect 可能缺这个字段）。</param>
    /// <returns>带时区的时刻；缺值时为 <see cref="DateTimeOffset.MinValue"/>。</returns>
    /// <remarks>
    /// Docker 的 JSON 里时间始终是 UTC，但 SDK 反序列化后 <see cref="DateTime.Kind"/> 可能是
    /// <see cref="DateTimeKind.Unspecified"/>（表现为「本地时间」）。按 UTC 解释它是唯一与协议一致的选择。
    /// </remarks>
    private static DateTimeOffset ToUtc(DateTime? value) =>
        value is null
            ? DateTimeOffset.MinValue
            : value.Value.Kind == DateTimeKind.Local
                ? new DateTimeOffset(value.Value)
                : new DateTimeOffset(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc));

    /// <summary>
    /// 同步收集拉取进度消息的 <see cref="IProgress{T}"/> 实现。
    /// </summary>
    /// <remarks>
    /// <para><b>为什么不用 <c>System.Progress&lt;JSONMessage&gt;</c></b>：它把回调 <c>Post</c> 到线程池，
    /// 于是 <c>await CreateImageAsync(...)</c> 返回时队列里可能还有没执行完的回调——
    /// 「拉取失败」的错误消息会被漏掉（错误检查在 await 之后做），于是失败被报成成功。
    /// 同步实现没有这个时间窗。</para>
    /// <para><b>为什么可以不上锁</b>：SDK 在单条读取循环里顺序回调，不存在并发进入。
    /// 这是依赖库行为的前提，因此写在这里而不是靠猜。</para>
    /// </remarks>
    private sealed class PullCollector : IProgress<JSONMessage>
    {
        private readonly ILogger _logger;
        private readonly string _hostId;
        private readonly string _reference;
        private readonly ImageProgressAggregator _aggregator = new();
        private readonly IOperationProgressPublisher? _publisher;
        private readonly string? _progressToken;
        private readonly ProgressPublishThrottle _throttle = new(TimeSpan.FromMilliseconds(200));
        private string? _failure;

        /// <summary>
        /// 初始化进度收集器。
        /// </summary>
        /// <param name="logger">日志（逐层进度记 Debug，完成与失败记 Information / Warning）。</param>
        /// <param name="hostId">主机标识（写进日志便于定位是哪台主机）。</param>
        /// <param name="reference">镜像引用（写进日志便于定位是哪个镜像）。</param>
        /// <param name="publisher">进度发布器；为 <see langword="null"/> 时不推实时进度。</param>
        /// <param name="progressToken">进度令牌（与 <paramref name="publisher"/> 配套）。</param>
        public PullCollector(
            ILogger logger,
            string hostId,
            string reference,
            IOperationProgressPublisher? publisher = null,
            string? progressToken = null)
        {
            _logger = logger;
            _hostId = hostId;
            _reference = reference;
            _publisher = publisher;
            _progressToken = progressToken;
        }

        /// <summary>
        /// 已见到的层数（按带层 ID 的进度消息计）。
        /// </summary>
        public int LayerCount { get; private set; }

        /// <inheritdoc />
        public void Report(JSONMessage message)
        {
            ArgumentNullException.ThrowIfNull(message);

            // 先记错误：一旦失败，后续进度消息没有意义，但仍要继续读完（不能提前抛，
            // 那会让 SDK 的连接处于未读完状态）。
            if (message.Error?.Message is { Length: > 0 } error)
            {
                this.RecordFailure(error);
                return;
            }

            var status = message.Status ?? String.Empty;

            if (status.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
            {
                this.RecordFailure(status);
                return;
            }

            if (message.ID is { Length: > 0 })
            {
                this.LayerCount++;
            }

            // 聚合总体进度并转发（0.5.0）。失败与完成消息也要转发：
            // 「拉取失败」必须让界面立刻停下来，而不是停在 87% 一直转。
            this._aggregator.Update(message);
            this.Publish(message);

            // Digest 那条是最后一条成功标记；其余逐层进度只进 Debug，避免刷屏。
            if (status.StartsWith("Digest:", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation(
                    "主机 {HostId} 镜像 {Reference} 拉取完成：{Status}",
                    _hostId,
                    _reference,
                    status);

                return;
            }

            _logger.LogDebug(
                "主机 {HostId} 镜像 {Reference}：{LayerId} {Status}",
                _hostId,
                _reference,
                message.ID ?? "-",
                status);
        }

        /// <summary>
        /// 转发一次进度。
        /// </summary>
        /// <param name="message">原始进度消息。</param>
        private void Publish(JSONMessage message)
        {
            if (_publisher is null || String.IsNullOrWhiteSpace(_progressToken))
            {
                return;
            }

            if (!_throttle.ShouldPublish())
            {
                return;
            }

            var failure = message.Error?.Message;

            var progress = new Abstractions.Realtime.OperationProgress(
                _progressToken,
                "pull",
                this._aggregator.Percent,
                this._aggregator.LastStatus ?? String.Empty,
                Done: false,
                Error: failure);

            // fire-and-forget：进度推送失败不能影响拉取本身。
            _ = _publisher.PublishAsync(progress).AsTask();
        }

        /// <summary>
        /// 拉取失败时抛出业务异常。
        /// </summary>
        /// <exception cref="BusinessException">进度流里出现过错误时抛 <c>1402</c>。</exception>
        /// <remarks>
        /// 归成 <c>1402</c>/500：能从进度流里读到的失败原因无法判断是「仓库不让你拉」还是
        /// 「网络中断」，但两者都不是「资源不存在」（那是 404，由 SDK 抛异常走 1401）。
        /// 把守护进程给的原因原样带上，调用方与用户都能看到真正的原因。
        /// </remarks>
        public void ThrowIfFailed()
        {
            if (_failure is not null)
            {
                throw new BusinessException(
                    ErrorCodes.DockerApiFailed,
                    $"拉取镜像 {_reference} 失败：{_failure}");
            }
        }

        /// <summary>
        /// 记录第一条错误（后续错误不再覆盖——第一条通常最接近根因）。
        /// </summary>
        /// <param name="reason">错误原因。</param>
        private void RecordFailure(string reason)
        {
            if (_failure is not null)
            {
                return;
            }

            _failure = reason;

            _logger.LogWarning(
                "主机 {HostId} 镜像 {Reference} 拉取失败：{Reason}",
                _hostId,
                _reference,
                reason);
        }
    }
}

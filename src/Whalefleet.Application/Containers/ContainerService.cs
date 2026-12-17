using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

using Docker.DotNet;
using Docker.DotNet.Models;

using Microsoft.Extensions.Logging;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Auditing;
using Whalefleet.Application.Common;
using Whalefleet.Application.Docker;
using Whalefleet.Core.Auditing;
using Whalefleet.Core.Composes;
using Whalefleet.Core.Permissions;

using SdkState = Docker.DotNet.Models.State;

namespace Whalefleet.Application.Containers;

/// <summary>
/// 容器查询用例（列表 / 详情 / 日志），对应 <c>/api/v1/hosts/{hostId}/containers/*</c>。
/// </summary>
/// <remarks>
/// <para><b>为什么全部是「投影」</b>：SDK 的 <c>ContainerListResponse</c> / <c>ContainerInspectResponse</c>
/// 是对守护进程 JSON 的直译，字段随 Docker 版本增删。直接透传的后果是：前端要么跟着 SDK 升级改代码，
/// 要么在响应里找不到自己依赖的字段。这里的每个投影都在 <c>ContainerSummaries.cs</c> 里写明了语义，
/// 因此「响应里有什么」由本项目决定，不由 Docker 版本决定。</para>
/// <para><b>主机校验不在这里</b>：主机是否存在（<c>1300</c>）与当前用户能否看见它（<c>1501</c>）由
/// Api 层的 <c>CurrentHostMiddleware</c> 在进入本服务前完成；本服务只负责「拿客户端 + 调 Docker + 翻译异常」。</para>
/// <para><b>外部响应按可空处理</b>：SDK 模型把很多字段声明为非空，但它们的值来自另一个进程的 JSON。
/// 缺字段时抛 <see cref="NullReferenceException"/> 会被兜底成 <c>9999</c>/500，而这明明是「对端数据不全」，
/// 因此所有映射都按可空写，缺失就退化成空值而不是崩掉。</para>
/// <para><b>日志纪律</b>：只记主机标识、容器标识与条数，<b>不</b>记日志内容与环境变量
/// （命令输出里常有密码、Token——记进来等于把凭据写进日志文件）。</para>
/// </remarks>
public sealed partial class ContainerService
{
    /// <summary>
    /// 列表默认每页条数。
    /// </summary>
    private const int _defaultPageSize = 20;

    /// <summary>
    /// 列表每页条数上限。
    /// </summary>
    /// <remarks>
    /// 上限用于挡住「pageSize=100000」这种把整台宿主机容器一次吐出去的要求，避免响应体失控。
    /// </remarks>
    private const int _maxPageSize = 100;

    /// <summary>
    /// <c>tail</c> 上限。
    /// </summary>
    /// <remarks>
    /// <para>日志是一次性整体返回的，<c>tail</c> 多大响应就多大。这里<b>报错</b>而不是悄悄夹紧：
    /// 调用方要 100 万行却只拿到 1 万行，会以为「日志就这么多」——错误比静默截断诚实。</para>
    /// <para><b>0.5.0 从 10000 收紧到 5000</b>：日志改为结构化行数组后，
    /// 单行还要带时间戳与序号，响应体比纯文本大了一截。
    /// 而一次首屏加载 5000 行已经远超「看清问题」的需要——
    /// 真要更多，前端可以用 <c>until</c> 逐页往前翻，下载端点则完全不受此上限约束。</para>
    /// </remarks>
    private const int _maxLogTail = 5000;

    /// <summary>
    /// <c>waitSeconds</c> 上限。
    /// </summary>
    private const int _maxWaitSeconds = 300;

    /// <summary>
    /// <c>signal</c> 长度上限。
    /// </summary>
    /// <remarks>
    /// 信号名最长也就十来个字符（<c>SIGRTMIN</c> / <c>SIGRTMAX</c> 一类），
    /// 上限给到 32 已足够宽松；再长就只能是注入内容或拼错了。
    /// </remarks>
    private const int _maxSignalLength = 32;

    private readonly IDockerHostAccessor _accessor;
    private readonly ContainerAuthorizationService _authorization;
    private readonly ContainerAssignmentCoordinator _coordinator;
    private readonly IContainerAssignmentStore _assignmentStore;
    private readonly ContainerSnapshotCache _snapshots;
    private readonly IAuditLogger _audit;
    private readonly ILogger<ContainerService> _logger;

    /// <summary>
    /// 初始化容器查询用例。
    /// </summary>
    /// <param name="accessor">主机访问器（解析主机并取得 Docker 客户端）。</param>
    /// <param name="audit">审计日志（活动日志的数据源）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="authorization">容器授权服务（主机级 / 容器级操作的授权判定）。</param>
    /// <param name="coordinator">容器分配协调器（按主机串行化分配变更）。</param>
    /// <param name="assignmentStore">容器分配存储。</param>
    /// <param name="snapshots">容器列表快照缓存（复用短窗口内的守护进程列表，避免每次筛选都重拉全量）。</param>
    /// <exception cref="ArgumentNullException">任一依赖为 <see langword="null"/>。</exception>
    public ContainerService(
        IDockerHostAccessor accessor,
        IAuditLogger audit,
        ILogger<ContainerService> logger,
        ContainerAuthorizationService authorization,
        ContainerAssignmentCoordinator coordinator,
        IContainerAssignmentStore assignmentStore,
        ContainerSnapshotCache snapshots)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(snapshots);

        _authorization = authorization;
        _coordinator = coordinator;
        _assignmentStore = assignmentStore;
        _snapshots = snapshots;
        _accessor = accessor;
        _audit = audit;
        _logger = logger;
    }

    /// <summary>
    /// 在开始下载前验证容器 read 权限。
    /// </summary>
    public Task<string> AuthorizeReadAsync(
        string hostId,
        string containerId,
        CancellationToken cancellationToken = default) =>
        _authorization.EnsureAsync(hostId, containerId, Permission.ContainerRead, cancellationToken);

    /// <summary>
    /// 列出主机上的容器。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">查询请求（是否含已停止、分页）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>当前页数据与总数。</returns>
    /// <exception cref="BusinessException">
    /// 主机不可达（<c>1301</c>）、已停用（<c>1302</c>）、Docker 调用失败（<c>1402</c>）或超时（<c>1403</c>）。
    /// </exception>
    /// <remarks>
    /// 默认只列运行中的容器，与 <c>docker ps</c> 一致；<c>all=true</c> 才等价于 <c>docker ps -a</c>。
    /// </remarks>
    public async Task<ContainerListResult> ListAsync(
        string hostId,
        ListContainersRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var filter = ResolveStateFilter(request);
        var project = ResolveProject(request.Project);

        // 分面计数包含项目、标签、搜索及权限过滤，当前状态仅影响分页结果。
        var scoped = await this.FetchContainersAsync(hostId, project, cancellationToken).ConfigureAwait(false);
        var matching = ApplySearch(scoped, request.Search, request.Label);
        var (visible, effectivePermissions) = await this
            .FilterVisibleAsync(hostId, matching, cancellationToken)
            .ConfigureAwait(false);
        var counts = CountFacets(visible);
        var filtered = ApplyState(visible, filter);

        // 客户端**显式**指定排序字段时才重排：那时顺序是用户要的；没指定就保持守护进程
        // 返回的顺序（创建时间降序），它本来就是稳定的，额外重排只会让「翻页时看到的东西变了」
        // 更难解释。排序必须在分页之前，否则 total 不变而每页内容错位。
        var ordered = Sort(filtered, request.SortBy, request.SortDir);

        var pageIndex = request.Unpaged ? 0 : Math.Max(request.PageIndex ?? 0, 0);
        var pageSize = request.Unpaged
            ? ordered.Count
            : Math.Clamp(request.PageSize ?? _defaultPageSize, 1, _maxPageSize);

        _logger.LogDebug(
            "主机 {HostId} 容器列表：共 {Total} 个（状态={State}，搜索={Search}，项目={Project}，排序={SortBy}/{SortDir}），返回第 {PageIndex} 页（每页 {PageSize}）",
            hostId,
            ordered.Count,
            filter.Kind,
            String.IsNullOrWhiteSpace(request.Search) ? "无" : request.Search.Trim(),
            project ?? "全部",
            request.SortBy ?? "默认",
            request.SortDir ?? "desc",
            pageIndex,
            pageSize);

        return new ContainerListResult(
            [.. ordered
                .Skip(pageIndex * pageSize)
                .Take(pageSize)
                .Select(item => MapSummary(item) with { EffectivePermissions = [.. effectivePermissions[item.ID]] })],
            ordered.Count,
            pageIndex,
            pageSize,
            counts);
    }

    /// <summary>
    /// 解析 Compose 项目名过滤。
    /// </summary>
    /// <param name="project">原始项目名。</param>
    /// <returns>项目名；未指定时返回 <see langword="null"/>。</returns>
    /// <exception cref="BusinessException">项目名非法（<c>1000</c>）。</exception>
    /// <remarks>
    /// <b>必须校验</b>：项目名会拼进守护进程的标签过滤串
    /// （<c>label=com.docker.compose.project=&lt;name&gt;</c>），
    /// 不校验等于把任意字符串透传给 Docker——它可能带上 <c>=</c> 或逗号，
    /// 从而变成「另一个过滤条件」，症状是「筛出来的容器莫名其妙少了几个」。
    /// </remarks>
    private static string? ResolveProject(string? project)
    {
        if (String.IsNullOrWhiteSpace(project))
        {
            return null;
        }

        var trimmed = project.Trim();

        if (!ComposeProject.IsValidName(trimmed))
        {
            throw BusinessException.Validation(
                "project 不是合法的 Compose 项目名（只能是小写字母、数字、连字符与下划线，且以字母或数字开头）");
        }

        return trimmed;
    }

    /// <summary>
    /// 构建守护进程的过滤条件。
    /// </summary>
    /// <param name="project">Compose 项目名；未指定时返回 <see langword="null"/>（不加过滤）。</param>
    /// <returns>过滤条件；无过滤时返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>为什么下推到守护进程而不是拉回来再筛</b>：守护进程的标签过滤是**索引级**的，
    /// 成本与命中数成正比；而「拉全量回来在内存里筛」的代价等于「列全机容器」——
    /// 一台跑着两百个容器的宿主机上，编排详情页每 5 秒轮询一次就会把接口打满。
    /// <br/>
    /// <b>键的写法是 <c>标签名=标签值</c></b>：只写标签名（<c>com.docker.compose.project</c>）
    /// 表示「有这个标签就行」，值不参与匹配。
    /// </remarks>
    private static Dictionary<string, IDictionary<string, bool>>? BuildFilters(string? project)
    {
        if (project is null)
        {
            return null;
        }

        return new Dictionary<string, IDictionary<string, bool>>(StringComparer.Ordinal)
        {
            ["label"] = new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                [$"{ComposeLabels.Project}={project}"] = true,
            },
        };
    }

    /// <summary>
    /// 状态筛选的解析结果。
    /// </summary>
    /// <param name="Kind">筛选种类（用于日志与调试）。</param>
    /// <param name="OnlyRunning">是否只保留运行类容器（<c>true</c> 时剔除未运行的）。</param>
    /// <param name="OnlyStopped">是否只保留未运行且**不是失败**的容器。</param>
    /// <param name="OnlyFailed">是否只保留失败容器（未运行且退出码非零）。</param>
    /// <remarks>
    /// <para><b>四档必须互斥</b>：界面上它们是并排的四个筛选项，
    /// 「全部」的数字要等于另外三个之和（见 <see cref="ContainerListCounts"/>）。
    /// 「已停止」因此**不含**失败容器——失败是单独的一档。</para>
    /// <para><b>这里不再有「是否向守护进程要已停止的容器」这一项</b>：
    /// 守护进程调用固定取全量（分面计数需要），状态筛选一律在内存里做。</para>
    /// </remarks>
    private sealed record StateFilter(
        string Kind,
        bool OnlyRunning,
        bool OnlyStopped,
        bool OnlyFailed)
    {
        /// <summary>
        /// 全部容器。
        /// </summary>
        public static StateFilter All { get; } = new(ContainerStateFilter.All, false, false, false);

        /// <summary>
        /// 仅运行中。
        /// </summary>
        public static StateFilter Running { get; } = new(ContainerStateFilter.Running, true, false, false);

        /// <summary>
        /// 仅未运行且不是失败。
        /// </summary>
        public static StateFilter Stopped { get; } = new(ContainerStateFilter.Stopped, false, true, false);

        /// <summary>
        /// 仅失败容器（Docker 状态为 dead）。
        /// </summary>
        public static StateFilter Failed { get; } = new(ContainerStateFilter.Failed, false, false, true);

        /// <summary>
        /// 判断某个容器是否命中本筛选。
        /// </summary>
        /// <param name="state">Docker 原始状态文本。</param>
        /// <returns>命中返回 <see langword="true"/>。</returns>
        public bool Matches(string? state)
        {
            if (this.OnlyRunning)
            {
                return ContainerStatus.IsRunning(state);
            }

            if (this.OnlyStopped)
            {
                return !ContainerStatus.IsRunning(state) && !ContainerStatus.IsFailed(state);
            }

            if (this.OnlyFailed)
            {
                return ContainerStatus.IsFailed(state);
            }

            return true;
        }
    }

    /// <summary>
    /// 解析请求里的状态筛选。
    /// </summary>
    /// <param name="request">列表请求。</param>
    /// <returns>筛选解析结果。</returns>
    /// <remarks>
    /// <b>优先级：<c>state</c> &gt; <c>all</c></b>。<c>state</c> 是新契约，
    /// <c>all</c> 是旧契约（布尔开关表达不了「仅未运行」）。旧客户端不发 <c>state</c>，
    /// 因此按 <c>all</c> 的旧语义处理：<c>true</c> = 全部，<c>false</c> / 省略 = 仅运行中。
    /// <br/>
    /// <b>未知值按「全部」处理</b>，与排序字段同策略：筛选值来自客户端，
    /// 版本错配时不该让整个列表 400。
    /// </remarks>
    private static StateFilter ResolveStateFilter(ListContainersRequest request)
    {
        var state = request.State?.Trim();

        if (String.IsNullOrEmpty(state))
        {
            return request.All == true ? StateFilter.All : StateFilter.Running;
        }

        return state.ToLowerInvariant() switch
        {
            ContainerStateFilter.Running => StateFilter.Running,
            ContainerStateFilter.Stopped => StateFilter.Stopped,
            ContainerStateFilter.Failed => StateFilter.Failed,
            _ => StateFilter.All
        };
    }

    /// <summary>
    /// 按 Compose 项目范围收敛容器集合（剔除一次性容器）。
    /// </summary>
    /// <param name="containers">守护进程返回的容器。</param>
    /// <param name="project">Compose 项目名；非空时剔除一次性容器（见 <see cref="IsOneOff"/>）。</param>
    /// <returns>收敛后的容器。</returns>
    /// <remarks>
    /// ⚠️ **一次性容器只在按项目过滤时剔除**。
    ///
    /// `docker compose run` 产生的容器带 `com.docker.compose.oneoff=True`，
    /// 它跑完就退出、随即被删掉——但在那之前它确实存在，
    /// 因此**普通的容器列表照常显示它**（那是用户自己起的容器）。
    /// 而在编排详情页里，它不是「某个服务」，
    /// 混进去会让「服务数」与实际声明的服务数对不上。
    ///
    /// 剔除放在内存里而不是守护进程的过滤串：
    /// Docker 的 label 过滤器表达不了「标签值不等于某值」。
    /// </remarks>
    private static IReadOnlyList<ContainerListResponse> ApplyProjectScope(
        IReadOnlyList<ContainerListResponse> containers,
        string? project)
    {
        if (project is null)
        {
            return containers;
        }

        return [.. containers.Where(container =>
            container.Labels is not null
            && container.Labels.TryGetValue(ComposeLabels.Project, out var value)
            && String.Equals(value, project, StringComparison.Ordinal)
            && !IsOneOff(container))];
    }

    /// <summary>
    /// 取主机上的容器快照（已按项目范围收敛）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="project">Compose 项目名；为空表示不限项目。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>容器快照。</returns>
    /// <remarks>
    /// <b>为什么抽出来</b>：容器列表与容器占用页都要「取全量容器快照」，
    /// 而这条路径要经过<b>快照缓存</b>——两处各写一遍的话，
    /// 缓存键与过滤串很容易漂移（同一个缓存键却带不同的项目过滤）。
    /// </remarks>
    private async Task<IReadOnlyList<ContainerListResponse>> FetchContainersAsync(
        string hostId,
        string? project,
        CancellationToken cancellationToken)
    {
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        // 计数覆盖所有状态，切换状态时可复用同一份 Docker 快照。
        var containers = await _snapshots.GetOrFetchAsync(
            hostId,
            true,
            project,
            async token =>
            {
                var list = await DockerErrorTranslator.ExecuteAsync(
                    () => client.Containers.ListContainersAsync(
                        new ContainersListParameters
                        {
                            All = true,
                            Filters = BuildFilters(project),
                        },
                        token),
                    "容器列表",
                    token).ConfigureAwait(false);

                // 复制一份：缓存持有的是独立快照，不能跟着本次调用的产物一起被改
                return [.. list];
            },
            cancellationToken).ConfigureAwait(false);

        return ApplyProjectScope(containers, project);
    }

    /// <summary>
    /// 按容器级读权限过滤容器。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="containers">待过滤的容器集合。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可见容器与其有效权限集。</returns>
    /// <remarks>
    /// ⚠️ **过滤先于计数**：不可见的容器既不出现在结果里，也不计入任何计数，
    /// 否则「这台机器上有几个看不见的容器」本身就是信息泄露。
    /// </remarks>
    private async Task<(List<ContainerListResponse> Visible, Dictionary<string, IReadOnlySet<string>> Permissions)>
        FilterVisibleAsync(
        string hostId,
        IReadOnlyList<ContainerListResponse> containers,
        CancellationToken cancellationToken)
    {
        var host = await _accessor.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        var visible = new List<ContainerListResponse>();
        var effectivePermissions = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);

        foreach (var container in containers)
        {
            var effective = await _authorization
                .GetPermissionsAsync(host.Id, container.ID, cancellationToken)
                .ConfigureAwait(false);
            if (effective.Contains(Permission.ContainerRead))
            {
                effectivePermissions[container.ID] = effective;
                visible.Add(container);
            }
        }

        return (visible, effectivePermissions);
    }

    /// <summary>
    /// 列出可见的运行中容器，并按关键字与标签给出匹配子集。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="search">关键字；为空时不做关键字过滤。</param>
    /// <param name="label">Docker 标签键或键值对；为空时不做标签过滤。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>取数范围（采样范围 + 展示范围）。</returns>
    /// <remarks>
    /// <para><b>为什么把「采样范围」与「展示范围」分成两段</b>：
    /// 采样范围决定「谁在被采样」，展示范围决定「谁出现在界面上」。
    /// 筛选<b>只</b>收敛展示范围 ⇒ 换关键字不会让另一批容器接管 Docker 流，
    /// 也不会让「采样覆盖率」随筛选条件漂移。</para>
    /// <para><b>为什么筛选语义与容器列表完全一致</b>：复用 <see cref="ApplySearch"/>，
    /// 免得「列表里搜得到、占用页搜不到」——两处规则各写一遍，迟早会漂。</para>
    /// </remarks>
    public async Task<ContainerUsageScope> ListUsageScopeAsync(
        string hostId,
        string? search,
        string? label,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);

        // ⚠️ **权限过滤在筛选之前**：先筛后授权会让「不可见的容器命中了几个」成为可观测的副作用。
        var scoped = await this.FetchContainersAsync(hostId, null, cancellationToken).ConfigureAwait(false);
        var (visible, _) = await this.FilterVisibleAsync(hostId, scoped, cancellationToken).ConfigureAwait(false);

        // 占用排名只关心「还活着」的容器：已停止的不占资源，混进来只会稀释排名。
        var running = ApplyState(visible, StateFilter.Running);

        // 展示范围 = 采样范围 ∩ 筛选条件
        var matched = ApplySearch(running, search, label);

        return new ContainerUsageScope(
            [.. running.Select(MapSummary)],
            [.. matched.Select(MapSummary)]);
    }

    /// <summary>
    /// 按标签和关键字过滤容器。
    /// </summary>
    /// <param name="containers">容器集合。</param>
    /// <param name="search">搜索关键字；为空时不做关键字过滤。</param>
    /// <param name="label">Docker 标签键或键值对。</param>
    /// <returns>命中的容器。</returns>
    /// <remarks>
    /// ⚠️ **刻意不匹配启动命令**：命令里常含密钥、路径与参数，
    /// 把它当搜索面既容易命中无关内容，也会让用户以为「搜出来的就是相关的那个」。
    /// <br/>
    /// 匹配规则与镜像列表一致（见 <c>ImageService.Filter</c>）：在**服务端内存**里过滤，
    /// 因为分页也在服务端做——前端过滤只能筛到当前页，规则会与后端漂移。
    /// </remarks>
    private static IReadOnlyList<ContainerListResponse> ApplySearch(
        IReadOnlyList<ContainerListResponse> containers,
        string? search,
        string? label)
    {
        IEnumerable<ContainerListResponse> matching = containers;
        if (!String.IsNullOrWhiteSpace(label))
        {
            var parts = label.Trim().Split('=', 2);
            matching = matching.Where(container =>
                container.Labels is not null
                && container.Labels.TryGetValue(parts[0], out var value)
                && (parts.Length == 1 || String.Equals(value, parts[1], StringComparison.Ordinal)));
        }

        if (!String.IsNullOrWhiteSpace(search))
        {
            var keyword = search.Trim();
            matching = matching.Where(container =>
                Contains(MapName(container.Names, container.ID ?? String.Empty), keyword)
                || Contains(container.Image, keyword)
                || Contains(container.ID, keyword));
        }

        return ReferenceEquals(matching, containers) ? containers : [.. matching];
    }

    /// <summary>
    /// 按状态筛选容器。
    /// </summary>
    /// <param name="containers">容器集合。</param>
    /// <param name="filter">状态筛选。</param>
    /// <returns>命中的容器。</returns>
    /// <remarks>
    /// ⚠️ **必须在分页之前**：分页也在服务端内存里做，先分页再过滤会让
    /// <c>total</c> 与实际命中数对不上（页脚说 100 个、翻过去却只有 3 个）。
    /// </remarks>
    private static IReadOnlyList<ContainerListResponse> ApplyState(
        IReadOnlyList<ContainerListResponse> containers,
        StateFilter filter)
    {
        return [.. containers.Where(container =>
            filter.Matches(container.State))];
    }

    /// <summary>
    /// 统计四个状态桶的数量（界面上那四个筛选项旁边的数字）与按项目的分组计数。
    /// </summary>
    /// <param name="containers">**状态筛选之前**的容器集合（已按项目范围与关键字收敛）。</param>
    /// <returns>分面计数（含按项目维度）。</returns>
    /// <remarks>
    /// <para>⚠️ **必须在状态筛选之前统计**：计数要同时给出四个桶，
    /// 而状态筛选只保留其中一档。若在筛选之后统计，另外三档永远是 0，
    /// 筛选条就失去了对照意义。</para>
    /// <br/>
    /// 四档互斥：运行中 / 已停止（未运行且非失败）/ 失败（未运行且退出码非零），
    /// 因此「已停止」用减法得出——它必须等于「全部 − 运行中 − 失败」。
    /// </remarks>
    private static ContainerListCounts CountFacets(List<ContainerListResponse> containers)
    {
        var running = 0;
        var failed = 0;
        var projects = new Dictionary<string, (int Total, int Running)>(StringComparer.Ordinal);

        foreach (var container in containers)
        {
            var isRunning = ContainerStatus.IsRunning(container.State);

            if (isRunning)
            {
                running++;
            }
            else if (ContainerStatus.IsFailed(container.State))
            {
                failed++;
            }

            // ⚠️ **按项目统计与四档计数共用同一遍循环、同一份集合**：
            // 两者口径必须完全一致（都在状态筛选之前），分成两遍统计迟早会漂。
            // 不属于任何 Compose 项目的容器归到空串键（界面显示「未分组」）。
            var project = MapComposeProject(container) ?? String.Empty;
            projects.TryGetValue(project, out var projectCounts);
            projects[project] = (projectCounts.Total + 1, projectCounts.Running + (isRunning ? 1 : 0));
        }

        var all = containers.Count;

        return new ContainerListCounts(all, running, all - running - failed, failed)
        {
            // 按序数升序输出：字典本身无序，但接口输出必须稳定
            // （否则同一个主机两次刷新的项目顺序不同，快照测试与前端 diff 都会莫名失败）。
            ByProject = projects
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .ToDictionary(
                    entry => entry.Key,
                    entry => new ContainerProjectCount(entry.Value.Total, entry.Value.Running),
                    StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// 判断容器是不是 Compose 的一次性容器（<c>docker compose run</c> 产生的）。
    /// </summary>
    /// <param name="container">守护进程返回的容器。</param>
    /// <returns>是一次性容器返回 <see langword="true"/>。</returns>
    private static bool IsOneOff(ContainerListResponse container) =>
        container.Labels is not null
        && container.Labels.TryGetValue(ComposeLabels.OneOff, out var value)
        && String.Equals(value, "True", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 关键字包含判断（不区分大小写）。
    /// </summary>
    /// <param name="haystack">被检查的文本。</param>
    /// <param name="needle">关键字。</param>
    /// <returns>命中返回 <see langword="true"/>。</returns>
    private static bool Contains(string? haystack, string needle) =>
        haystack?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// 按请求指定的字段排序。
    /// </summary>
    /// <param name="containers">守护进程返回的容器。</param>
    /// <param name="sortBy">排序字段（见 <see cref="ContainerSortField"/>）；为空表示不排序。</param>
    /// <param name="sortDir">排序方向；<c>asc</c> 为升序，其余按降序。</param>
    /// <returns>排序后的容器；未指定字段时原样返回。</returns>
    /// <remarks>
    /// <b>同值项用容器 ID 兜底排序</b>：<see cref="List{T}.Sort(Comparison{T})"/> 是不稳定排序，
    /// 而 <c>docker compose up</c> 一次拉起的一批容器创建时间戳常常完全相同。
    /// 没有次级键时，同两个容器在两次翻页之间可能换位，用户会以为有容器凭空消失了。
    /// <br/>
    /// <b>字符串用序数比较</b>：受当前区域设置影响的大小写排序会随系统语言变化，
    /// 同一个列表在不同机器上顺序不同，无法复现。
    /// </remarks>
    private static IReadOnlyList<ContainerListResponse> Sort(
        IReadOnlyList<ContainerListResponse> containers,
        string? sortBy,
        string? sortDir)
    {
        if (String.IsNullOrWhiteSpace(sortBy))
        {
            return [.. containers];
        }

        var field = sortBy.Trim();
        var descending = !String.Equals(sortDir?.Trim(), "asc", StringComparison.OrdinalIgnoreCase);

        Comparison<ContainerListResponse> comparison = field switch
        {
            ContainerSortField.Name => (x, y) =>
                String.CompareOrdinal(NameKey(x), NameKey(y)),
            ContainerSortField.Image => (x, y) =>
                String.CompareOrdinal(ImageKey(x), ImageKey(y)),
            ContainerSortField.State => (x, y) =>
                String.CompareOrdinal(x.State ?? String.Empty, y.State ?? String.Empty),
            // 默认分支（含未知的未来字段）：退回创建时间，而不是拒绝请求
            _ => (x, y) => x.Created.CompareTo(y.Created),
        };

        var sorted = containers
            .Select((container, index) => (Container: container, Index: index))
            .ToList();

        sorted.Sort((x, y) =>
        {
            var result = descending ? comparison(y.Container, x.Container) : comparison(x.Container, y.Container);

            // 主键有差异时**必须返回主键的比较结果**——否则排序字段会被彻底忽略，
            // 顺序退化成「按 ID 排」（症状：按名称排序，界面看起来却像按 ID 排）。
            if (result != 0)
            {
                return result;
            }

            // 同值时用 ID 兜底，保证顺序稳定；ID 也相同（理论上不会）时回退到原下标
            var byId = String.CompareOrdinal(x.Container.ID ?? String.Empty, y.Container.ID ?? String.Empty);

            return byId != 0 ? byId : x.Index.CompareTo(y.Index);
        });

        return [.. sorted.Select(item => item.Container)];
    }

    /// <summary>
    /// 容器名排序键。
    /// </summary>
    /// <remarks>
    /// 复用 <see cref="MapName"/>：它已经把「去前导斜杠 / 无名退化为短 ID」处理好了。
    /// 排序键必须与表格里显示的字符串一致——否则会出现「按名称升序，但看起来没排」
    /// （因为用户看到的名字是去掉斜杠后的，键却带着斜杠），而这很难自查。
    /// </remarks>
    private static string NameKey(ContainerListResponse container) =>
        MapName(container.Names, container.ID ?? String.Empty);

    /// <summary>
    /// 镜像名排序键：缺失时依次回退到镜像 ID、容器 ID。
    /// </summary>
    private static string ImageKey(ContainerListResponse container) =>
        container.Image ?? container.ImageID ?? container.ID ?? String.Empty;

    /// <summary>
    /// 查询容器详情。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">查询请求（容器标识）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>容器详情投影。</returns>
    /// <exception cref="BusinessException">
    /// 容器标识为空（<c>1000</c>）、容器不存在（<c>1401</c>）、主机不可达（<c>1301</c>）或 Docker 调用失败（<c>1402</c>）。
    /// </exception>
    public async Task<ContainerDetail> InspectAsync(
        string hostId,
        InspectContainerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var containerId = RequireContainerId(request.ContainerId);
        containerId = await _authorization
            .EnsureAsync(hostId, containerId, Permission.ContainerRead, cancellationToken)
            .ConfigureAwait(false);
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        var container = await DockerErrorTranslator.ExecuteAsync(
            () => client.Containers.InspectContainerAsync(containerId, cancellationToken),
            $"容器 {containerId}",
            cancellationToken).ConfigureAwait(false);

        _logger.LogDebug("主机 {HostId} 查询容器 {ContainerId} 详情", hostId, containerId);

        // 敏感读：详情里包含 env，而 env 常含密码与 token。
        // 写写操作全记之外，这是少数几个值得留痕的读操作之一。
        await _audit.RecordAsync(
            new AuditLogDraft
            {
                Category = AuditCategory.Activity,
                Action = AuditActions.ContainerInspect,
                Outcome = AuditOutcome.Success,
                HostName = hostId,
                TargetType = AuditTargetTypes.Container,
                TargetId = container.ID ?? containerId,
                TargetName = MapInspectName(container.Name, container.ID),
            },
            cancellationToken).ConfigureAwait(false);

        var permissions = await _authorization
            .GetPermissionsAsync(hostId, container.ID ?? containerId, cancellationToken)
            .ConfigureAwait(false);

        return MapDetail(container) with { EffectivePermissions = [.. permissions] };
    }

    /// <summary>
    /// 读取并审计原始的 Docker inspect 响应。
    /// </summary>
    public async Task<JsonElement> InspectRawAsync(
        string hostId, InspectContainerRequest request, CancellationToken cancellationToken)
    {
        var id = RequireContainerId(request.ContainerId);
        if (id.StartsWith('/'))
        {
            id = id[1..];
        }

        if (id.Length == 0 || !Char.IsAsciiLetterOrDigit(id[0]) ||
            id.Any(character => !Char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-')))
        {
            throw BusinessException.Validation("容器标识无效");
        }

        id = await _authorization
            .EnsureAsync(hostId, id, Permission.ContainerRead, cancellationToken)
            .ConfigureAwait(false);
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);
        var json = await DockerErrorTranslator.ExecuteAsync(
            () => RawContainerInspect.ReadAsync(client, id, cancellationToken),
            $"容器 {id}", cancellationToken).ConfigureAwait(false);
        await _audit.RecordAsync(new AuditLogDraft
        {
            Category = AuditCategory.Activity,
            Action = AuditActions.ContainerInspect,
            Outcome = AuditOutcome.Success,
            HostName = hostId,
            TargetType = AuditTargetTypes.Container,
            TargetId = json.TryGetProperty("Id", out var identifier) && identifier.ValueKind == JsonValueKind.String
                ? identifier.GetString() : id,
            TargetName = json.TryGetProperty("Name", out var name) && name.ValueKind == JsonValueKind.String
                ? name.GetString()?.TrimStart('/') : null,
            Detail = "inspect-raw",
        }, cancellationToken).ConfigureAwait(false);
        return json;
    }

    /// <summary>
    /// 读取容器日志（一次性返回，结构化行数组）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">日志请求（容器标识、行数、起止时间等）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>日志行（序号从 1 起）。</returns>
    /// <exception cref="BusinessException">
    /// 容器标识为空或 <c>tail</c> 越界（<c>1000</c>）、容器不存在（<c>1401</c>）、
    /// 主机不可达（<c>1301</c>）或 Docker 调用失败（<c>1402</c>）。
    /// </exception>
    /// <remarks>
    /// <para><b>为什么仍然不支持 follow</b>：一次性 HTTP 响应跟着日志流没有意义
    /// （连接会一直挂到容器退出）。实时日志走 0.5.0 的 SignalR 推送
    /// （<c>ContainerLogHub</c>）。</para>
    /// <para><b>为什么恒定请求时间戳</b>：客户端要按时间排序、要定位到具体时刻，
    /// 而 Docker 只在 <c>timestamps=1</c> 时才给行首前缀。
    /// 「页面上要不要显示时间戳」是<b>展示</b>决策，不该由<b>取数</b>决定——
    /// 否则同一个接口在两个页面下会给出不同形状的数据。</para>
    /// </remarks>
    public async Task<ContainerLogsResult> GetLogsAsync(
        string hostId,
        ContainerLogsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var containerId = RequireContainerId(request.ContainerId);
        var tail = RequireTail(request.Tail);
        containerId = await _authorization
            .EnsureAsync(hostId, containerId, Permission.ContainerRead, cancellationToken)
            .ConfigureAwait(false);
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        var parameters = new ContainerLogsParameters
        {
            // stdout 与 stderr 都是用户要看的输出，默认全给；只要 stderr 是排查场景里的例外需求。
            ShowStdout = true,
            ShowStderr = request.IncludeStderr ?? true,
            Timestamps = true,
            Tail = tail?.ToString(CultureInfo.InvariantCulture),
            Since = request.Since?.ToString(CultureInfo.InvariantCulture),
            Until = request.Until?.ToString(CultureInfo.InvariantCulture),
        };

        var collector = new LogCollector();
        var parser = new ContainerLogParser(stripTimestampPrefix: true);
        var lines = new List<Abstractions.Realtime.ContainerLogLine>();
        var seq = 1;

        await DockerErrorTranslator.ExecuteAsync(
            () => client.Containers.GetContainerLogsAsync(containerId, parameters, collector, cancellationToken),
            $"容器 {containerId} 的日志",
            cancellationToken).ConfigureAwait(false);

        // 逐行回调 → 逐行产出。SDK 每次给的是一整行（不含换行符），
        // 详见 ContainerLogParser 的说明——直接拼接会得到「所有日志挤成一行」。
        foreach (var chunk in collector.Chunks)
        {
            foreach (var parsed in parser.Append(chunk))
            {
                lines.Add(new Abstractions.Realtime.ContainerLogLine(seq++, parsed.Timestamp, parsed.Content));
            }
        }

        _logger.LogInformation(
            "读取主机 {HostId} 上容器 {ContainerId} 的日志：{LineCount} 行（tail={Tail}，since={Since}，until={Until}）",
            hostId,
            containerId,
            lines.Count,
            parameters.Tail ?? "全部",
            parameters.Since ?? "不限",
            parameters.Until ?? "不限");

        // 「被截断」= 守护进程手上可能还有更早的日志没给我们。
        // 判据是「请求了 N 行且正好拿回 N 行」——拿回不足 N 行说明日志总共就这么多。
        // 这只是**可能**而非确定（容器恰好写了 N 行时也会为 true），
        // 但它足以让前端决定要不要显示「向上加载更多」：
        // 万一没有更多，向上加载一次拿到 0 行就知道到底了。
        var truncated = tail is { } requested && lines.Count >= requested;

        return new ContainerLogsResult(containerId, lines, truncated);
    }

    /// <summary>
    /// 创建容器（仅创建，<b>不</b>自动启动）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">创建请求（精选字段）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新容器的 ID 与守护进程提示。</returns>
    /// <exception cref="BusinessException">
    /// 字段非法（<c>1000</c>）、镜像不存在（<c>1401</c>）、主机不可达（<c>1301</c>）或 Docker 调用失败（<c>1402</c>）。
    /// </exception>
    /// <remarks>
    /// <b>为什么创建与启动分开</b>：两者失败原因完全不同（镜像 / 参数 vs 端口占用 / 依赖未就绪），
    /// 合成一步会让「容器建出来了但没起来」变成一个既不是成功也不是可重试失败的中间态——
    /// 分开后调用方看得见中间结果，也能在启动失败时重试而不重建容器。
    /// </remarks>
    public async Task<ContainerCreatedResult> CreateAsync(
        string hostId,
        CreateContainerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);
        await _authorization.EnsureUnrestrictedAsync(hostId, cancellationToken).ConfigureAwait(false);

        var parameters = BuildCreateParameters(request);
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        var created = await DockerErrorTranslator.ExecuteAsync(
            () => client.Containers.CreateContainerAsync(parameters, cancellationToken),
            $"镜像 {parameters.Image}",
            cancellationToken).ConfigureAwait(false);

        // 容器列表变了：快照立刻作废，否则新容器要等一个 TTL 才出现在列表里
        _snapshots.Invalidate(hostId);

        _logger.LogInformation(
            "主机 {HostId} 创建容器 {ContainerId}（镜像={Image}，名称={Name}）",
            hostId,
            created.ID,
            parameters.Image,
            parameters.Name ?? "（随机）");

        await this.RecordContainerActivityAsync(
            AuditActions.ContainerCreate,
            hostId,
            created.ID,
            parameters.Name,
            $"镜像={parameters.Image}",
            cancellationToken).ConfigureAwait(false);

        return new ContainerCreatedResult(created.ID, created.Warnings is null ? [] : [.. created.Warnings]);
    }

    /// <summary>
    /// 启动容器。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">启动请求（容器标识）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表示异步操作的任务。</returns>
    /// <exception cref="BusinessException">容器标识为空（<c>1000</c>）、容器不存在（<c>1401</c>）或 Docker 调用失败（<c>1402</c>）。</exception>
    public async Task StartAsync(
        string hostId,
        StartContainerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var containerId = RequireContainerId(request.ContainerId);
        containerId = await _authorization
            .EnsureAsync(hostId, containerId, Permission.ContainerWrite, cancellationToken)
            .ConfigureAwait(false);
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        await this.ExecuteStateChangeAsync(
            () => client.Containers.StartContainerAsync(containerId, new ContainerStartParameters(), cancellationToken),
            containerId,
            "启动",
            cancellationToken).ConfigureAwait(false);

        _snapshots.Invalidate(hostId);

        _logger.LogInformation("主机 {HostId} 启动容器 {ContainerId}", hostId, containerId);

        await this.RecordContainerActivityAsync(
            AuditActions.ContainerStart,
            hostId,
            containerId,
            containerName: null,
            detail: null,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 停止容器（先发 SIGTERM，超时后 SIGKILL）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">停止请求（容器标识、等待秒数）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表示异步操作的任务。</returns>
    /// <exception cref="BusinessException">容器标识为空或 <c>waitSeconds</c> 越界（<c>1000</c>）、容器不存在（<c>1401</c>）或 Docker 调用失败（<c>1402</c>）。</exception>
    public async Task StopAsync(
        string hostId,
        StopContainerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var containerId = RequireContainerId(request.ContainerId);
        var waitSeconds = RequireWaitSeconds(request.WaitSeconds);
        containerId = await _authorization
            .EnsureAsync(hostId, containerId, Permission.ContainerWrite, cancellationToken)
            .ConfigureAwait(false);
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        // 省略等待秒数时不传值：由守护进程用它自己的默认值（10 秒），
        // 在服务端写死同一个数字只会在 Docker 改默认值时静默跑偏。
        var parameters = new ContainerStopParameters { WaitBeforeKillSeconds = waitSeconds };

        await this.ExecuteStateChangeAsync(
            () => client.Containers.StopContainerAsync(containerId, parameters, cancellationToken),
            containerId,
            "停止",
            cancellationToken).ConfigureAwait(false);

        _snapshots.Invalidate(hostId);

        _logger.LogInformation(
            "主机 {HostId} 停止容器 {ContainerId}（等待={WaitSeconds}）",
            hostId,
            containerId,
            waitSeconds?.ToString(CultureInfo.InvariantCulture) ?? "默认");

        await this.RecordContainerActivityAsync(
            AuditActions.ContainerStop,
            hostId,
            containerId,
            containerName: null,
            detail: $"等待={waitSeconds?.ToString(CultureInfo.InvariantCulture) ?? "默认"}",
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 重启容器。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">重启请求（容器标识）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表示异步操作的任务。</returns>
    /// <exception cref="BusinessException">容器标识为空（<c>1000</c>）、容器不存在（<c>1401</c>）或 Docker 调用失败（<c>1402</c>）。</exception>
    public async Task RestartAsync(
        string hostId,
        RestartContainerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var containerId = RequireContainerId(request.ContainerId);
        containerId = await _authorization
            .EnsureAsync(hostId, containerId, Permission.ContainerWrite, cancellationToken)
            .ConfigureAwait(false);
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        await this.ExecuteStateChangeAsync(
            () => client.Containers.RestartContainerAsync(
                containerId,
                new ContainerRestartParameters(),
                cancellationToken),
            containerId,
            "重启",
            cancellationToken).ConfigureAwait(false);

        _snapshots.Invalidate(hostId);

        _logger.LogInformation("主机 {HostId} 重启容器 {ContainerId}", hostId, containerId);

        await this.RecordContainerActivityAsync(
            AuditActions.ContainerRestart,
            hostId,
            containerId,
            containerName: null,
            detail: null,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 终止容器（等价于 <c>docker kill</c>：直接把信号送到容器主进程）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">终止请求（容器标识、可选信号）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表示异步操作的任务。</returns>
    /// <exception cref="BusinessException">
    /// 容器标识为空或信号非法（<c>1000</c>）、容器不存在（<c>1401</c>）、
    /// 容器未运行（<c>1404</c>）或 Docker 调用失败（<c>1402</c>）。
    /// </exception>
    /// <remarks>
    /// <para><b>与「停止」的分工</b>：<c>stop</c> 先发 SIGTERM 并等优雅退出，
    /// <c>kill</c> <b>不等待</b>——默认 SIGKILL 直接终结进程，容器没有机会清理现场。
    /// 两者不是替代关系：正常停机用 <c>stop</c>，进程卡死时才用 <c>kill</c>。</para>
    /// <para><b>信号省略时不写死 <c>SIGKILL</c></b>：交给守护进程取默认值，
    /// 与 <c>stop</c> 的 <c>waitSeconds</c> 同一思路——守护进程改了默认值时，
    /// 写死的数字会静默跑偏。</para>
    /// <para><b>不预检容器状态</b>：守护进程对「容器未运行」回 409，
    /// 翻译后是 <c>1404</c>（资源当前状态不允许），已经足够可读；
    /// 而预检会多一次 inspect 并引入「检查之后状态又变了」的竞态。</para>
    /// </remarks>
    public async Task KillAsync(
        string hostId,
        KillContainerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var containerId = RequireContainerId(request.ContainerId);
        var signal = RequireSignal(request.Signal);
        containerId = await _authorization
            .EnsureAsync(hostId, containerId, Permission.ContainerWrite, cancellationToken)
            .ConfigureAwait(false);
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        var parameters = new ContainerKillParameters();

        // 只在给了信号时赋值：空串会被守护进程当成「非法信号名」而不是「用默认值」。
        if (signal is not null)
        {
            parameters.Signal = signal;
        }

        await DockerErrorTranslator.ExecuteAsync(
            () => client.Containers.KillContainerAsync(containerId, parameters, cancellationToken),
            $"容器 {containerId}",
            cancellationToken).ConfigureAwait(false);

        _snapshots.Invalidate(hostId);

        _logger.LogInformation(
            "主机 {HostId} 终止容器 {ContainerId}（信号={Signal}）",
            hostId,
            containerId,
            signal ?? "默认");

        await this.RecordContainerActivityAsync(
            AuditActions.ContainerKill,
            hostId,
            containerId,
            containerName: null,
            detail: $"信号={signal ?? "默认"}",
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 暂停容器（等价于 <c>docker pause</c>）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">暂停请求（容器标识）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表示异步操作的任务。</returns>
    /// <exception cref="BusinessException">
    /// 容器标识为空（<c>1000</c>）、容器不存在（<c>1401</c>）、
    /// 容器未运行（<c>1404</c>）或 Docker 调用失败（<c>1402</c>）。
    /// </exception>
    /// <remarks>
    /// <para><b>暂停 ≠ 停止</b>：暂停后容器进程仍在，只是不再占用 CPU；
    /// 它<b>仍占着</b>映射的端口与挂载的卷。因此「暂停中」的容器不能直接当「已停」看待。</para>
    /// <para><b>为什么要先 inspect</b>：守护进程对「已在暂停状态」与「容器未运行」
    /// 都回 409，但这两件事需要给用户不同的提示（一个「已经是了」，一个「先启动」）。
    /// 预检一次就能把它们分开，而幂等场景（重复点「暂停」）也就能按成功处理。</para>
    /// </remarks>
    public async Task PauseAsync(
        string hostId,
        PauseContainerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var containerId = RequireContainerId(request.ContainerId);
        containerId = await _authorization
            .EnsureAsync(hostId, containerId, Permission.ContainerWrite, cancellationToken)
            .ConfigureAwait(false);
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        var state = await InspectStateAsync(client, containerId, cancellationToken).ConfigureAwait(false);

        if (!state.Running)
        {
            throw BusinessException.Conflict($"容器 {containerId} 未在运行，无法暂停");
        }

        if (state.Paused)
        {
            // 已在目标状态：按成功处理（与「重复点启动」同一口径）
            _logger.LogDebug("容器 {ContainerId} 已处于暂停状态，按成功处理", containerId);
            return;
        }

        await DockerErrorTranslator.ExecuteAsync(
            () => client.Containers.PauseContainerAsync(containerId, cancellationToken),
            $"容器 {containerId}",
            cancellationToken).ConfigureAwait(false);

        _snapshots.Invalidate(hostId);

        _logger.LogInformation("主机 {HostId} 暂停容器 {ContainerId}", hostId, containerId);

        await this.RecordContainerActivityAsync(
            AuditActions.ContainerPause,
            hostId,
            containerId,
            containerName: null,
            detail: null,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 恢复容器（等价于 <c>docker unpause</c>）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">恢复请求（容器标识）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表示异步操作的任务。</returns>
    /// <exception cref="BusinessException">
    /// 容器标识为空（<c>1000</c>）、容器不存在（<c>1401</c>）、
    /// 容器未运行（<c>1404</c>）或 Docker 调用失败（<c>1402</c>）。
    /// </exception>
    /// <remarks>
    /// <para><b>与「启动」不是一回事</b>：本端点只解除<b>暂停</b>，容器随即继续跑；
    /// 而 <c>start</c> 是把<b>已停止</b>的容器跑起来。对一个已停止的容器调用本端点
    /// 只会得到「容器未运行」——这正是它应该给的答案。</para>
    /// <para><b>为什么先 inspect</b>：同 <see cref="PauseAsync"/>——
    /// 「未暂停」与「未运行」都回 409，但需要不同的提示。</para>
    /// </remarks>
    public async Task ResumeAsync(
        string hostId,
        ResumeContainerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var containerId = RequireContainerId(request.ContainerId);
        containerId = await _authorization
            .EnsureAsync(hostId, containerId, Permission.ContainerWrite, cancellationToken)
            .ConfigureAwait(false);
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        var state = await InspectStateAsync(client, containerId, cancellationToken).ConfigureAwait(false);

        if (!state.Running)
        {
            throw BusinessException.Conflict($"容器 {containerId} 未在运行，无法恢复");
        }

        if (!state.Paused)
        {
            // 已在目标状态：按成功处理（与「重复点启动」同一口径）
            _logger.LogDebug("容器 {ContainerId} 未处于暂停状态，按成功处理", containerId);
            return;
        }

        await DockerErrorTranslator.ExecuteAsync(
            () => client.Containers.UnpauseContainerAsync(containerId, cancellationToken),
            $"容器 {containerId}",
            cancellationToken).ConfigureAwait(false);

        _snapshots.Invalidate(hostId);

        _logger.LogInformation("主机 {HostId} 恢复容器 {ContainerId}", hostId, containerId);

        await this.RecordContainerActivityAsync(
            AuditActions.ContainerResume,
            hostId,
            containerId,
            containerName: null,
            detail: null,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 删除容器。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">删除请求（容器标识、是否强制）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表示异步操作的任务。</returns>
    /// <exception cref="BusinessException">
    /// 容器标识为空（<c>1000</c>）、容器不存在（<c>1401</c>）、
    /// 运行中且未指定 <c>force</c>（<c>1404</c>）或 Docker 调用失败（<c>1402</c>）。
    /// </exception>
    /// <remarks>
    /// <b>不删数据卷</b>：即使容器用了匿名卷，也不传 <c>RemoveVolumes</c>——删容器顺手删卷是
    /// 不可逆的数据丢失，而 API 里没有任何地方能让调用方看出「这次删除顺便带走了数据」。
    /// </remarks>
    public async Task RemoveAsync(
        string hostId,
        RemoveContainerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(request);

        var containerId = RequireContainerId(request.ContainerId);
        var force = request.Force ?? false;
        containerId = await _authorization
            .EnsureAsync(hostId, containerId, Permission.ContainerWrite, cancellationToken)
            .ConfigureAwait(false);
        var client = await _accessor.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);

        // 审计要的是「删除时的名字」：删完之后守护进程再也查不到它，
        // 而历史记录里只剩一个 64 位哈希是无法辨认的。
        var containerName = await TryResolveContainerNameAsync(client, containerId, cancellationToken)
            .ConfigureAwait(false);

        await this.RemoveAsync(client, containerId, force, hostId, cancellationToken).ConfigureAwait(false);

        _snapshots.Invalidate(hostId);

        await this.RecordContainerActivityAsync(
            AuditActions.ContainerRemove,
            hostId,
            containerId,
            containerName,
            $"强制={force}",
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 用已有客户端删除单个容器（批量删除端点移除后只剩单条删除在用它）。
    /// </summary>
    /// <param name="client">该主机的 Docker 客户端。</param>
    /// <param name="containerId">容器标识。</param>
    /// <param name="force">是否强制删除。</param>
    /// <param name="hostId">主机标识（仅用于日志）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表示异步操作的任务。</returns>
    private async Task RemoveAsync(
        IDockerClient client,
        string containerId,
        bool force,
        string hostId,
        CancellationToken cancellationToken)
    {
        var parameters = new ContainerRemoveParameters { Force = force, RemoveVolumes = false };

        await DockerErrorTranslator.ExecuteAsync(
            () => client.Containers.RemoveContainerAsync(containerId, parameters, cancellationToken),
            $"容器 {containerId}",
            cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("主机 {HostId} 删除容器 {ContainerId}（强制={Force}）", hostId, containerId, force);
    }

    /// <summary>
    /// 写一条容器类活动审计。
    /// </summary>
    /// <param name="action">动作标识。</param>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="containerId">容器标识。</param>
    /// <param name="containerName">容器名快照（拿不到时回退为容器标识）。</param>
    /// <param name="detail">附加说明。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表示异步操作的任务。</returns>
    /// <remarks>
    /// <b>为什么大多数动作用容器标识当名字</b>：除了删除，其余动作都不会让容器消失，
    /// 名字随时能查到；而删除必须**先取名字再删**（见 <see cref="RemoveAsync(String, RemoveContainerRequest, CancellationToken)"/>），
    /// 否则「三个月前是谁删了那个 nginx」就只剩下一个 64 位哈希。
    /// </remarks>
    private Task RecordContainerActivityAsync(
        string action,
        string hostId,
        string containerId,
        string? containerName,
        string? detail,
        CancellationToken cancellationToken) =>
        _audit.RecordAsync(
            new AuditLogDraft
            {
                Category = AuditCategory.Activity,
                Action = action,
                Outcome = AuditOutcome.Success,
                HostName = hostId,
                TargetType = AuditTargetTypes.Container,
                TargetId = containerId,
                TargetName = String.IsNullOrWhiteSpace(containerName) ? containerId : containerName,
                Detail = detail,
            },
            cancellationToken);

    /// <summary>
    /// 尽力取容器名（失败不影响主流程）。
    /// </summary>
    /// <param name="client">该主机的 Docker 客户端。</param>
    /// <param name="containerId">容器标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>容器名；取不到时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>为什么只给删除用</b>：只有删除会让名字永久消失，因此值得多一次 inspect。
    /// 其余动作结束时容器还在，名字随时可查——给每次启停都多打一次调用是不划算的。
    /// </remarks>
    private static async Task<string?> TryResolveContainerNameAsync(
        IDockerClient client,
        string containerId,
        CancellationToken cancellationToken)
    {
        try
        {
            var container = await client.Containers
                .InspectContainerAsync(containerId, cancellationToken)
                .ConfigureAwait(false);

            return MapInspectName(container.Name, container.ID);
        }
        catch (Exception exception) when (exception is DockerApiException or HttpRequestException)
        {
            // 取不到就算了：审计宁可少一个名字，也不能因为这次探测失败而阻止删除。
            return null;
        }
    }

    /// <summary>
    /// 执行「目标状态已达成就算成功」的容器状态变更。
    /// </summary>
    /// <param name="operation">Docker 调用。</param>
    /// <param name="containerId">容器标识（用于日志与错误消息）。</param>
    /// <param name="action">动作名（用于日志）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表示异步操作的任务。</returns>
    /// <remarks>
    /// <para>启动已在运行的容器、停止已停止的容器时，守护进程返回 <c>304 Not Modified</c>。
    /// SDK 把它当失败抛出来，于是「重复点一下按钮」会变成一个 500——而这明明是成功的语义。</para>
    /// <para>类中只有这三个（启动 / 停止 / 重启）是幂等的；<b>删除</b>不适用：容器已经没了应当如实
    /// 报 <c>1401</c>，而不是假装删掉了什么。</para>
    /// </remarks>
    private async Task ExecuteStateChangeAsync(
        Func<Task> operation,
        string containerId,
        string action,
        CancellationToken cancellationToken)
    {
        try
        {
            await DockerErrorTranslator
                .ExecuteAsync(operation, $"容器 {containerId}", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BusinessException exception) when (
            exception.InnerException is DockerApiException { StatusCode: HttpStatusCode.NotModified })
        {
            _logger.LogDebug(
                "容器 {ContainerId} 已处于「{Action}」的目标状态，按成功处理（守护进程返回 304）",
                containerId,
                action);
        }
    }

    // SDK 把 Cmd / Env / Labels / WorkingDir / NetworkMode / PortBinding.HostIP 这类字段声明为**非空**，
    // 但它们实际都是可选的：SDK 序列化时会省略 null（与 Docker 的「未指定」语义一致），
    // 而传空数组 / 空串会被当成「显式清空」——例如把 Cmd 传成 [] 会让容器不带任何启动命令。
    // 因此这里必须传 null，只用 pragma 关掉与 SDK 标注的不一致。
#pragma warning disable CS8601

    /// <summary>
    /// 把创建请求映射成守护进程的创建参数，并完成全部本地校验。
    /// </summary>
    /// <param name="request">容器创建请求。</param>
    /// <returns>可直接提交给守护进程的创建参数。</returns>
    /// <exception cref="BusinessException">任一字段非法（<c>1000</c>）。</exception>
    /// <remarks>
    /// 在本地尽量把能判的都判掉，而不是把请求原样丢给守护进程再看它报不报错：
    /// 本地校验能给出<b>指向具体字段</b>的中文消息，而守护进程的 400 只会说「invalid parameter」。
    /// </remarks>
    private static CreateContainerParameters BuildCreateParameters(CreateContainerRequest request)
    {
        var (exposedPorts, portBindings) = BuildPorts(request.Ports);
        var (capAdd, capDrop) = AdvancedCreateOptions.BuildCapabilities(request.CapAdd, request.CapDrop);

        return new CreateContainerParameters
        {
            Image = RequireImage(request.Image),
            Name = RequireContainerName(request.Name),
            Cmd = request.Cmd is null ? null : [.. request.Cmd],
            Entrypoint = request.Entrypoint is null ? null : [.. request.Entrypoint],
            Env = RequireEnv(request.Env),
            Labels = request.Labels is null
                ? null
                : new Dictionary<string, string>(request.Labels, StringComparer.Ordinal),
            WorkingDir = request.WorkingDir,
            Hostname = request.Hostname,
            Tty = request.Tty ?? false,
            OpenStdin = request.StdinOpen ?? false,
            // 空串会被守护进程当成「显式指定空用户」，而不是「用镜像里的 USER」，
            // 因此这里把空串一并归一成 null。
            User = String.IsNullOrWhiteSpace(request.User) ? null : request.User.Trim(),
            ExposedPorts = exposedPorts,
            Healthcheck = AdvancedCreateOptions.BuildHealthCheck(request.HealthCheck),
            HostConfig = new HostConfig
            {
                AutoRemove = request.AutoRemove ?? false,
                NetworkMode = request.Network,
                Binds = RequireVolumes(request.Volumes),
                PortBindings = portBindings,
                RestartPolicy = BuildRestartPolicy(request.RestartPolicy),
                CapAdd = capAdd,
                CapDrop = capDrop,
                Devices = AdvancedCreateOptions.BuildDevices(request.Devices),
                Sysctls = AdvancedCreateOptions.BuildSysctls(request.Sysctls),
                Ulimits = AdvancedCreateOptions.BuildUlimits(request.Ulimits),
                LogConfig = AdvancedCreateOptions.BuildLogDriver(request.LogDriver),
                // 0 表示「不限制」，而把 0 显式传给守护进程与不传是等价的，
                // 因此这里直接写值（不限定为 null）——inspect 回读时统一投影成 null。
                Memory = AdvancedCreateOptions.RequireMemoryLimit(request.MemoryLimitBytes) ?? 0,
                NanoCPUs = AdvancedCreateOptions.RequireNanoCpus(request.NanoCpus) ?? 0,
            },
        };
    }

    /// <summary>
    /// 构建端口暴露与端口绑定两半参数。
    /// </summary>
    /// <param name="ports">请求里的端口映射。</param>
    /// <returns>暴露端口字典与绑定字典（无端口时为两个 <see langword="null"/>）。</returns>
    /// <exception cref="BusinessException">端口越界、协议非法或同一端口重复（<c>1000</c>）。</exception>
    /// <remarks>
    /// Docker 的创建接口把端口拆成两个字段（<c>ExposedPorts</c> 与 <c>HostConfig.PortBindings</c>），
    /// 键都是 <c>"容器端口/协议"</c>。对外只暴露一个有语义的 <c>containerPort</c>，
    /// 由这里负责把它翻译成两侧的键——两处键一旦拼得不一致，容器能建出来但端口不通。
    /// </remarks>
    private static (IDictionary<string, EmptyStruct>? Exposed, IDictionary<string, IList<PortBinding>>? Bindings)
        BuildPorts(IReadOnlyList<ContainerPortMapping>? ports)
    {
        if (ports is not { Count: > 0 })
        {
            return (null, null);
        }

        var exposed = new Dictionary<string, EmptyStruct>(StringComparer.Ordinal);
        var bindings = new Dictionary<string, IList<PortBinding>>(StringComparer.Ordinal);

        foreach (var port in ports)
        {
            RequirePortNumber(port.ContainerPort, "containerPort");

            var protocol = RequireProtocol(port.Type);
            var key = $"{port.ContainerPort.ToString(CultureInfo.InvariantCulture)}/{protocol}";

            if (!exposed.TryAdd(key, default))
            {
                throw new BusinessException(ErrorCodes.ValidationFailed, $"端口 {key} 在请求里出现了多次");
            }

            if (port.HostPort is not { } hostPort)
            {
                // 只暴露不绑定（等价于 Dockerfile 的 EXPOSE）：随机映射到宿主端口。
                continue;
            }

            RequirePortNumber(hostPort, "hostPort");

            bindings[key] =
            [
                new PortBinding
                {
                    HostPort = hostPort.ToString(CultureInfo.InvariantCulture),
                    // 空字符串会被守护进程当成「未指定」，显式转成 null 免得依赖它对空串的宽容。
                    HostIP = String.IsNullOrWhiteSpace(port.HostIp) ? null : port.HostIp.Trim(),
                },
            ];
        }

        return (exposed, bindings);
    }
#pragma warning restore CS8601

    /// <summary>
    /// 校验镜像名。
    /// </summary>
    /// <param name="image">请求里的镜像名。</param>
    /// <returns>去空白后的镜像名。</returns>
    /// <exception cref="BusinessException">为空时抛 <c>1000</c>。</exception>
    private static string RequireImage(string? image) =>
        String.IsNullOrWhiteSpace(image)
            ? throw new BusinessException(ErrorCodes.ValidationFailed, "image 不能为空")
            : image.Trim();

    /// <summary>
    /// 校验容器名。
    /// </summary>
    /// <param name="name">请求里的容器名。</param>
    /// <returns>去空白后的容器名；未指定时为 <see langword="null"/>（由守护进程随机命名）。</returns>
    /// <exception cref="BusinessException">字符集非法时抛 <c>1000</c>。</exception>
    /// <remarks>
    /// 规则来自 <c>docker run --name</c>：以字母或数字开头，其后只允许字母、数字与 <c>_ . -</c>。
    /// </remarks>
    private static string? RequireContainerName(string? name)
    {
        if (String.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var trimmed = name.Trim();
        var isValid = Char.IsAsciiLetterOrDigit(trimmed[0])
            && trimmed.All(c => Char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');

        return isValid
            ? trimmed
            : throw new BusinessException(
                ErrorCodes.ValidationFailed,
                $"容器名「{name}」只能包含字母、数字与 _ . -，且必须以字母或数字开头");
    }

    /// <summary>
    /// 校验环境变量列表。
    /// </summary>
    /// <param name="env">请求里的环境变量。</param>
    /// <returns>原样透传的环境变量；未指定时为 <see langword="null"/>。</returns>
    /// <exception cref="BusinessException">不是 <c>KEY=VALUE</c> 形式或 KEY 为空时抛 <c>1000</c>。</exception>
    private static List<string>? RequireEnv(IReadOnlyList<string>? env)
    {
        if (env is not { Count: > 0 })
        {
            return null;
        }

        var values = new List<string>(env.Count);

        foreach (var entry in env)
        {
            if (entry?.IndexOf('=', StringComparison.Ordinal) is not > 0)
            {
                throw new BusinessException(
                    ErrorCodes.ValidationFailed,
                    $"环境变量「{entry}」必须是 KEY=VALUE 形式且 KEY 不能为空");
            }

            values.Add(entry);
        }

        return values;
    }

    /// <summary>
    /// 校验挂载列表并拼成 <c>Binds</c> 形式。
    /// </summary>
    /// <param name="volumes">请求里的挂载。</param>
    /// <returns><c>source:destination[:ro]</c> 列表；未指定时为 <see langword="null"/>。</returns>
    /// <exception cref="BusinessException">来源或目标为空时抛 <c>1000</c>。</exception>
    /// <remarks>
    /// 用 <c>Binds</c> 而非 <c>Mounts</c>：前者同时支持宿主路径与具名卷（由守护进程判定），
    /// 后者需要调用方先说清楚是哪种挂载（<c>bind</c> / <c>volume</c>）——对外少一个必填字段。
    /// 路径本身的合法性（是否存在、是否允许访问）交给守护进程判定。
    /// </remarks>
    private static List<string>? RequireVolumes(IReadOnlyList<ContainerVolumeMapping>? volumes)
    {
        if (volumes is not { Count: > 0 })
        {
            return null;
        }

        var binds = new List<string>(volumes.Count);

        foreach (var volume in volumes)
        {
            var source = RequireText(volume.Source, "volumes[].source");
            var destination = RequireText(volume.Destination, "volumes[].destination");

            binds.Add(volume.ReadOnly == true ? $"{source}:{destination}:ro" : $"{source}:{destination}");
        }

        return binds;
    }

    /// <summary>
    /// 校验重启策略并映射成 SDK 枚举。
    /// </summary>
    /// <param name="policy">请求里的重启策略（Docker 线上写法）。</param>
    /// <returns>SDK 的重启策略对象；未指定时为 <c>no</c>。</returns>
    /// <exception cref="BusinessException">取值非法时抛 <c>1000</c>。</exception>
    private static RestartPolicy BuildRestartPolicy(string? policy)
    {
        if (String.IsNullOrWhiteSpace(policy))
        {
            return new RestartPolicy { Name = RestartPolicyKind.No };
        }

        var kind = policy.Trim().ToLowerInvariant() switch
        {
            "no" => RestartPolicyKind.No,
            "always" => RestartPolicyKind.Always,
            "on-failure" => RestartPolicyKind.OnFailure,
            "unless-stopped" => RestartPolicyKind.UnlessStopped,
            _ => throw new BusinessException(
                ErrorCodes.ValidationFailed,
                $"restartPolicy「{policy}」非法，只能是 no / always / on-failure / unless-stopped"),
        };

        return new RestartPolicy { Name = kind };
    }

    /// <summary>
    /// 校验端口号范围。
    /// </summary>
    /// <param name="port">端口号。</param>
    /// <param name="field">出错消息里的字段名（线上写法）。</param>
    /// <exception cref="BusinessException">越界时抛 <c>1000</c>。</exception>
    private static void RequirePortNumber(int port, string field)
    {
        if (port is < 1 or > 65535)
        {
            throw new BusinessException(
                ErrorCodes.ValidationFailed,
                $"{field} 必须在 1 到 65535 之间（当前 {port.ToString(CultureInfo.InvariantCulture)}）");
        }
    }

    /// <summary>
    /// 校验并归一化端口协议。
    /// </summary>
    /// <param name="protocol">请求里的协议。</param>
    /// <returns><c>tcp</c> 或 <c>udp</c>。</returns>
    /// <exception cref="BusinessException">取值非法时抛 <c>1000</c>。</exception>
    private static string RequireProtocol(string? protocol)
    {
        if (String.IsNullOrWhiteSpace(protocol))
        {
            return "tcp";
        }

        var normalized = protocol.Trim().ToLowerInvariant();

        return normalized is "tcp" or "udp"
            ? normalized
            : throw new BusinessException(
                ErrorCodes.ValidationFailed,
                $"协议「{protocol}」非法，只能是 tcp / udp");
    }

    /// <summary>
    /// 校验必填文本字段。
    /// </summary>
    /// <param name="value">字段值。</param>
    /// <param name="field">出错消息里的字段名（线上写法）。</param>
    /// <returns>去空白后的文本。</returns>
    /// <exception cref="BusinessException">为空时抛 <c>1000</c>。</exception>
    private static string RequireText(string? value, string field) =>
        String.IsNullOrWhiteSpace(value)
            ? throw new BusinessException(ErrorCodes.ValidationFailed, $"{field} 不能为空")
            : value.Trim();

    /// <summary>
    /// <c>waitSeconds</c> 范围校验。
    /// </summary>
    /// <param name="waitSeconds">请求里的等待秒数。</param>
    /// <returns>去空白后的秒数；未指定时为 <see langword="null"/>（用守护进程默认值）。</returns>
    /// <exception cref="BusinessException">越界时抛 <c>1000</c>。</exception>
    /// <remarks>
    /// 上限 300 秒：再长的优雅停止已经与「卡死」无法区分，与其让请求挂在那里不如直接报错。
    /// </remarks>
    private static uint? RequireWaitSeconds(int? waitSeconds) => waitSeconds switch
    {
        null => null,
        < 0 or > _maxWaitSeconds => throw new BusinessException(
            ErrorCodes.ValidationFailed,
            $"waitSeconds 必须在 0 到 {_maxWaitSeconds} 之间（省略表示用 Docker 默认值）"),
        _ => (uint)waitSeconds.Value,
    };

    /// <summary>
    /// 容器标识必填校验。
    /// </summary>
    /// <param name="containerId">请求里的容器标识。</param>
    /// <returns>去空白后的容器标识。</returns>
    /// <exception cref="BusinessException">为空时抛 <c>1000</c>。</exception>
    /// <remarks>
    /// <b>为什么不用 <c>[Required]</c> 特性 + 模型校验</b>：那样错误消息是框架生成的英文占位文本，
    /// 而本项目对外统一用中文可读消息（错误码 <c>1000</c> 的 message 会直接展示给用户）。
    /// </remarks>
    private static string RequireContainerId(string? containerId) =>
        String.IsNullOrWhiteSpace(containerId)
            ? throw new BusinessException(ErrorCodes.ValidationFailed, "containerId 不能为空")
            : containerId.Trim();

    /// <summary>
    /// 信号名校验。
    /// </summary>
    /// <param name="signal">请求里的信号名或信号号。</param>
    /// <returns>去空白后的信号；未指定时为 <see langword="null"/>（用守护进程默认值）。</returns>
    /// <exception cref="BusinessException">含空白字符或超长时抛 <c>1000</c>。</exception>
    /// <remarks>
    /// <b>只挡「明显非法」，不枚举合法信号</b>：信号集由内核决定（<c>signal(7)</c>），
    /// 而且 Docker 接受 <c>SIGKILL</c> / <c>KILL</c> / <c>9</c> 三种写法。
    /// 在本层维护一张白名单等于把内核的信号表拓一份——它会过时，而且过时后会把
    /// 「合法的自定义信号」误报成非法。合法性交给守护进程判（非法时回 400 → <c>1402</c>）。
    /// <br/>
    /// 但「含空白字符」与「超长」必须本地挡：这两种输入守护进程只会回一句看不懂的
    /// 「invalid signal」，而它们显然来自拼写或注入。
    /// </remarks>
    private static string? RequireSignal(string? signal)
    {
        if (String.IsNullOrWhiteSpace(signal))
        {
            return null;
        }

        var trimmed = signal.Trim();

        if (trimmed.Length > _maxSignalLength)
        {
            throw new BusinessException(
                ErrorCodes.ValidationFailed,
                $"signal 长度不能超过 {_maxSignalLength} 个字符");
        }

        if (trimmed.Any(Char.IsWhiteSpace))
        {
            throw new BusinessException(ErrorCodes.ValidationFailed, "signal 不能包含空白字符");
        }

        return trimmed;
    }

    /// <summary>
    /// 读取容器的运行状态（供「暂停 / 恢复」判定前置状态用）。
    /// </summary>
    /// <param name="client">该主机的 Docker 客户端。</param>
    /// <param name="containerId">容器标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>容器的运行状态。</returns>
    /// <remarks>
    /// <b>为什么用一个专门的辅助方法而不是在两处内联 inspect</b>：两处的判定完全相同
    /// （先看 Running 再看 Paused），内联两份意味着以后改口径时容易只改一处。
    /// </remarks>
    private static async Task<SdkState> InspectStateAsync(
        IDockerClient client,
        string containerId,
        CancellationToken cancellationToken)
    {
        var container = await DockerErrorTranslator.ExecuteAsync(
            () => client.Containers.InspectContainerAsync(containerId, cancellationToken),
            $"容器 {containerId}",
            cancellationToken).ConfigureAwait(false);

        return container.State
            ?? throw BusinessException.NotFound($"容器 {containerId} 没有状态信息");
    }

    /// <summary>
    /// <c>tail</c> 范围校验。
    /// </summary>
    /// <param name="tail">请求里的行数。</param>
    /// <returns>去掉空白后的行数文本；未指定时为 <see langword="null"/>。</returns>
    /// <exception cref="BusinessException">越界时抛 <c>1000</c>。</exception>
    private static int? RequireTail(int? tail) => tail switch
    {
        null => null,
        < 0 or > _maxLogTail => throw new BusinessException(
            ErrorCodes.ValidationFailed,
            $"tail 必须在 0 到 {_maxLogTail} 之间（省略表示全部）"),
        _ => tail,
    };

    /// <summary>
    /// 把列表项投影成对外结构。
    /// </summary>
    /// <param name="source">SDK 列表项。</param>
    /// <returns>列表项投影。</returns>
    private static ContainerSummary MapSummary(ContainerListResponse source)
    {
        return new ContainerSummary(
            Id: source.ID,
            Name: MapName(source.Names, source.ID),
            Image: source.Image,
            ImageId: source.ImageID,
            Command: source.Command,
            Created: ToUtc(source.Created),
            State: source.State,
            Status: source.Status,
            Ports: MapPorts(source.Ports),
            ComposeService: MapComposeService(source),
            ComposeProject: MapComposeProject(source),
            ExitCode: ContainerStatus.ParseExitCode(source.Status));
    }

    /// <summary>
    /// 取容器所属的 Compose 服务名。
    /// </summary>
    /// <param name="source">SDK 列表项。</param>
    /// <returns>服务名；不属于任何 Compose 项目时返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// ⚠️ **空串要退化成 <see langword="null"/>**：标签存在但值为空的情况是有的
    /// （用户手工 <c>docker run --label com.docker.compose.service= ...</c>）。
    /// 界面拿到空串会渲染出一个空白的「服务」格，而 <c>null</c> 能让它显示「—」。
    /// </remarks>
    private static string? MapComposeService(ContainerListResponse source)
    {
        if (source.Labels is null
            || !source.Labels.TryGetValue(ComposeLabels.Service, out var service))
        {
            return null;
        }

        var trimmed = service?.Trim();

        return String.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>
    /// 取容器所属的 Compose <b>项目名</b>。
    /// </summary>
    /// <param name="source">SDK 列表项。</param>
    /// <returns>项目名；不属于任何 Compose 项目时返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>与 <see cref="MapComposeService"/> 取自<b>同一处</b>——守护进程写在容器上的
    /// <c>com.docker.compose.*</c> 标签，因此两个字段永远指向同一个项目，
    /// 不会出现「服务名有、项目名没有」的半截状态。</para>
    /// <para>⚠️ **空串同样退化成 <see langword="null"/>**：理由与
    /// <see cref="MapComposeService"/> 相同——界面上「没有项目」要能显示成「—」，
    /// 而不是一段空白。</para>
    /// </remarks>
    private static string? MapComposeProject(ContainerListResponse source)
    {
        if (source.Labels is null
            || !source.Labels.TryGetValue(ComposeLabels.Project, out var project))
        {
            return null;
        }

        var trimmed = project?.Trim();

        return String.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>
    /// 把端口映射投影成对外结构，并按<b>确定性顺序</b>排列。
    /// </summary>
    /// <param name="source">SDK 端口项。</param>
    /// <returns>已排序的端口投影。</returns>
    /// <remarks>
    /// <para><b>为什么必须显式排序</b>：守护进程的 <c>GET /containers/json</c> 里
    /// <c>Ports</c> 数组的元素顺序<b>每次调用都可能不同</b>——它由 Go 侧遍历
    /// <c>map[Port]PortBinding</c> 生成，而 Go 的 map 迭代顺序是随机的。
    /// 直接透传的话，同一个容器在列表刷新后端口行的先后会来回跳，
    /// 用户会以为端口「变了」，而实际映射根本没变。</para>
    /// <para><b>排序键</b>：容器端口 ↑ → 协议（序数）→ 宿主端口（未映射的排最后）→
    /// 绑定地址等级（未指定 / 通配 → IPv4 → IPv6）→ 绑定地址（序数）。
    /// 末位用绑定地址兜底，保证**全序**——否则两个完全同键的端口仍可能换位。</para>
    /// <para><b>同端口多绑定是常态</b>：<c>-p 8080:80</c> 会被 Docker 记成
    /// <c>0.0.0.0</c> 与 <c>::</c> 两条（IPv4 + IPv6 各一条）。
    /// 「把它们合并成一行」是**展示层**的事，服务端只负责给出稳定且可预期的顺序。</para>
    /// </remarks>
    private static IReadOnlyList<ContainerPort> MapPorts(IList<PortSummary>? source)
    {
        if (source is null || source.Count == 0)
        {
            return [];
        }

        return
        [
            .. source
                .Select(MapPort)
                .OrderBy(port => port.PrivatePort)
                .ThenBy(port => port.Type, StringComparer.Ordinal)
                // 未映射的端口（只暴露不绑定）排在最后：它们没有宿主端口可比
                .ThenBy(port => port.PublicPort ?? Int32.MaxValue)
                .ThenBy(port => IpRank(port.Ip))
                .ThenBy(port => port.Ip ?? String.Empty, StringComparer.Ordinal)
        ];
    }

    /// <summary>
    /// 绑定地址的排序等级。
    /// </summary>
    /// <param name="ip">绑定地址；<see langword="null"/> 表示未指定。</param>
    /// <returns>等级值，越小越靠前。</returns>
    /// <remarks>
    /// 顺序：具体 IPv4 → IPv4 通配 → 具体 IPv6 → IPv6 通配 → 未指定。
    /// <br/>
    /// <b>为什么 IPv4 家族在前</b>：<c>-p 8080:80</c> 会被 Docker 记成
    /// <c>0.0.0.0</c> 与 <c>::</c> 两条，两条都指「所有网卡」，但 IPv4 是绝大多数场景
    /// 真正能访问到的那一个。把它排在前面，客户端「取第一个」就能拿到对的地址。
    /// <br/>
    /// <b>为什么具体地址优先于通配</b>：具体地址是更多信息（只监听某张网卡）。
    /// </remarks>
    private static int IpRank(string? ip)
    {
        if (String.IsNullOrWhiteSpace(ip))
        {
            return 4;
        }

        if (ip == "0.0.0.0")
        {
            return 1;
        }

        if (ip == "::")
        {
            return 3;
        }

        return ip.Contains(':', StringComparison.Ordinal) ? 2 : 0;
    }

    /// <summary>
    /// 取容器名。
    /// </summary>
    /// <param name="names">SDK 返回的名字列表（首个名字带前导斜杠，如 <c>/nginx</c>）。</param>
    /// <param name="id">容器 ID（无名字时用来兜底）。</param>
    /// <returns>不带前导斜杠的名字；一个名字都没有时退化为 12 位短 ID。</returns>
    /// <remarks>
    /// 前导斜杠来自 Docker 内部路径式命名（<c>/nginx</c>），对用户没有意义，所有展示位置都不该带上。
    /// </remarks>
    private static string MapName(IList<string>? names, string id)
    {
        var name = names?.FirstOrDefault()?.TrimStart('/');
        return String.IsNullOrEmpty(name) ? ShortId(id) : name;
    }

    /// <summary>
    /// 从 <c>inspect</c> 响应里取容器名。
    /// </summary>
    /// <param name="name">inspect 返回的单个名字（带前导斜杠）。</param>
    /// <param name="id">容器 ID（无名字时用来兜底）。</param>
    /// <returns>不带前导斜杠的名字。</returns>
    /// <remarks>
    /// <b>为什么不复用 <see cref="MapName(IList{String}?, String)"/></b>：list 接口给的是
    /// 名字数组，inspect 给的是单个字符串——两者类型不同，重载即可，
    /// 但刻意分开命名，避免调用方以为「两个接口的命名规则一样」。
    /// </remarks>
    private static string MapInspectName(string? name, string? id)
    {
        var trimmed = name?.TrimStart('/');

        return !String.IsNullOrEmpty(trimmed)
            ? trimmed
            : ShortId(id ?? String.Empty);
    }

    /// <summary>
    /// 取 12 位短 ID。
    /// </summary>
    /// <param name="id">容器或镜像 ID。</param>
    /// <returns>前 12 个字符；不足 12 位时原样返回。</returns>
    private static string ShortId(string id) => id.Length <= 12 ? id : id[..12];

    /// <summary>
    /// 把端口映射投影成对外结构。
    /// </summary>
    /// <param name="source">SDK 端口项。</param>
    /// <returns>端口投影。</returns>
    private static ContainerPort MapPort(PortSummary source) => new(
        PrivatePort: source.PrivatePort,
        PublicPort: source.PublicPort,
        Type: source.Type,
        Ip: source.IP);

    /// <summary>
    /// 把 inspect 结果投影成对外结构。
    /// </summary>
    /// <param name="source">SDK 详情。</param>
    /// <returns>详情投影。</returns>
    private static ContainerDetail MapDetail(ContainerInspectResponse source) => new(
        Id: source.ID,
        Name: source.Name?.TrimStart('/') ?? String.Empty,
        Created: ToUtc(source.Created),
        // inspect 顶层的 Image 是**镜像 ID**（sha256:…），镜像名在 Config.Image 里。
        // 对外契约里的 Image 指镜像名，故取 Config.Image。
        Image: source.Config?.Image ?? source.Image,
        State: MapState(source.State, source.RestartCount),
        Config: MapConfig(source.Config),
        HostConfig: MapHostConfig(source.HostConfig),
        Mounts: source.Mounts is null ? [] : [.. source.Mounts.Select(MapMount)],
        Networks: MapNetworks(source.NetworkSettings?.Networks),
        Ports: MapInspectPorts(source)) { ImageId = source.Image };

    /// <summary>
    /// 把 inspect 里的端口映射投影成对外结构，并按<b>确定性顺序</b>排列。
    /// </summary>
    /// <param name="source">SDK 详情。</param>
    /// <returns>已排序的端口投影。</returns>
    /// <remarks>
    /// <para><b>为什么详情页也要给端口</b>：「编辑并重建」要把端口映射回填进表单，
    /// 而<b>详情接口不给它就没有地方可回填</b>。若表单里是空的而重建时又整份替换，
    /// 用户就会在「我只是改了个环境变量」的动作里丢掉全部端口映射。</para>
    /// <para><b>数据源与列表端点不同</b>：列表拿的是 <c>GET /containers/json</c> 的
    /// <c>Ports</c> 数组，而 inspect 给的是 <c>HostConfig.PortBindings</c>（字典）。
    /// 两者表达的同一件事，因此这里的投影要自己拼出「容器端口 + 协议 + 宿主端口 + 绑定地址」。</para>
    /// <para><b>排序与列表端点同口径</b>（容器端口 ↑ → 协议 → 宿主端口 → 绑定地址等级 → 绑定地址），
    /// 否则同一个容器在列表页与详情页会给出不同的端口顺序。</para>
    /// </remarks>
    private static IReadOnlyList<ContainerPort> MapInspectPorts(ContainerInspectResponse source)
    {
        var bindings = source.HostConfig?.PortBindings;
        var ports = new List<ContainerPort>();

        foreach (var (key, bindingList) in bindings ?? new Dictionary<string, IList<PortBinding>>())
        {
            var (privatePort, protocol) = ParsePortKey(key);

            if (privatePort is null)
            {
                continue;
            }

            if (bindingList is null || bindingList.Count == 0)
            {
                // 「只暴露不绑定」：镜像声明了 EXPOSE 但没有 -p
                ports.Add(new ContainerPort(privatePort.Value, null, protocol, null));
                continue;
            }

            foreach (var binding in bindingList)
            {
                // SDK 的 PortBinding.HostPort 是**字符串**（Docker 的 JSON 里端口号是字符串），
                // 而对外的 ContainerPort.PublicPort 是数值——转换在这里做。
                int? hostPort = Int32.TryParse(binding.HostPort, out var parsed) ? parsed : null;

                ports.Add(new ContainerPort(privatePort.Value, hostPort, protocol, binding.HostIP));
            }
        }

        return
        [
            .. ports
                .OrderBy(port => port.PrivatePort)
                .ThenBy(port => port.Type, StringComparer.Ordinal)
                .ThenBy(port => port.PublicPort ?? Int32.MaxValue)
                .ThenBy(port => IpRank(port.Ip))
                .ThenBy(port => port.Ip ?? String.Empty, StringComparer.Ordinal)
        ];
    }

    /// <summary>
    /// 解析 Docker 的端口键（<c>"8080/tcp"</c> 或 <c>"8080"</c>）。
    /// </summary>
    /// <param name="key">端口键。</param>
    /// <returns>容器端口与协议；解析不出来时容器端口为 <see langword="null"/>。</returns>
    private static (int? PrivatePort, string Protocol) ParsePortKey(string key)
    {
        var separator = key.IndexOf('/', StringComparison.Ordinal);

        var portText = separator < 0 ? key : key[..separator];
        var protocol = separator < 0 ? "tcp" : key[(separator + 1)..];

        return Int32.TryParse(portText, out var port) ? (port, protocol) : (null, "tcp");
    }

    /// <summary>
    /// 投影运行状态。
    /// </summary>
    /// <param name="source">SDK 状态。</param>
    /// <param name="restartCount">
    /// 累计重启次数。<b>取自 inspect 的根对象</b>——它不在 <c>State</c> 里，
    /// 因此必须由调用方传入，而不是在这里读 <c>source</c>。
    /// </param>
    /// <returns>状态投影。</returns>
    private static ContainerState MapState(SdkState? source, long restartCount) => new(
        Status: source?.Status ?? String.Empty,
        Running: source?.Running ?? false,
        Paused: source?.Paused ?? false,
        Restarting: source?.Restarting ?? false,
        StartedAt: ParseTimestamp(source?.StartedAt),
        FinishedAt: ParseTimestamp(source?.FinishedAt),
        // 运行中的容器 ExitCode 恒为 0，给出去会被读成「已正常退出」，因此运行中一律返回 null。
        ExitCode: source is null || source.Running ? null : source.ExitCode,
        OomKilled: source?.OOMKilled ?? false,
        RestartCount: restartCount,
        // 未配健康检查时 Docker 不返回 Health 对象，统一归到 None（不是 null）——
        // 「没配」与「查不到」是两件事，混成一个值就没法在界面上分开表达
        HealthStatus: ContainerHealth.FromInspect(source?.Health?.Status))
    {
        HealthFailingStreak = source?.Health?.FailingStreak,
        HealthLastCheckedAt = source?.Health?.Log?.LastOrDefault() is { End: var end } && end != default
            ? ToUtc(end) : null,
    };

    /// <summary>
    /// 投影启动配置。
    /// </summary>
    /// <param name="source">SDK 配置。</param>
    /// <returns>启动配置投影。</returns>
    private static ContainerConfigDetail MapConfig(ContainerConfig? source) => new(
        Image: source?.Image ?? String.Empty,
        Cmd: source?.Cmd is null ? [] : [.. source.Cmd],
        Entrypoint: source?.Entrypoint is null ? [] : [.. source.Entrypoint],
        Env: source?.Env is null ? [] : [.. source.Env],
        Labels: source?.Labels is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(source.Labels, StringComparer.Ordinal),
        WorkingDir: source?.WorkingDir ?? String.Empty,
        Hostname: source?.Hostname ?? String.Empty,
        User: source?.User ?? String.Empty,
        Tty: source?.Tty ?? false);

    /// <summary>
    /// 投影宿主侧配置。
    /// </summary>
    /// <param name="source">SDK 宿主配置。</param>
    /// <returns>宿主侧配置投影。</returns>
    /// <remarks>
    /// <c>Memory</c> / <c>NanoCPUs</c> 为 0 表示**未限制**，对外统一成 <see langword="null"/>：
    /// 0 字节内存上限是没法运行的状态，把它当成「限制为 0」会让前端显示成一台跑不起来的容器。
    /// </remarks>
    private static ContainerHostConfigDetail MapHostConfig(HostConfig? source) => new(
        RestartPolicy: MapRestartPolicy(source?.RestartPolicy?.Name),
        AutoRemove: source?.AutoRemove ?? false,
        NetworkMode: source?.NetworkMode ?? String.Empty,
        Privileged: source?.Privileged ?? false,
        MemoryLimitBytes: source is null || source.Memory == 0 ? null : source.Memory,
        NanoCpus: source is null || source.NanoCPUs == 0 ? null : source.NanoCPUs)
    {
        LogDriver = source?.LogConfig?.Type,
        ReadOnlyRootFilesystem = source?.ReadonlyRootfs,
    };

    /// <summary>
    /// 把重启策略枚举还原成 Docker 的线上写法。
    /// </summary>
    /// <param name="kind">SDK 枚举值。</param>
    /// <returns>线上写法（<c>no</c> / <c>always</c> / <c>on-failure</c> / <c>unless-stopped</c>）。</returns>
    /// <remarks>
    /// 直接用 <c>ToString()</c> 会得到 <c>OnFailure</c> 这种 .NET 命名，而 <c>docker inspect</c> 与
    /// 前端表单里用的是 <c>on-failure</c>。对外契约跟随 Docker 线上写法，避免前端为每个枚举值做一次映射。
    /// </remarks>
    private static string MapRestartPolicy(RestartPolicyKind? kind) => kind switch
    {
        RestartPolicyKind.Always => "always",
        RestartPolicyKind.OnFailure => "on-failure",
        RestartPolicyKind.UnlessStopped => "unless-stopped",
        _ => "no",
    };

    /// <summary>
    /// 投影挂载。
    /// </summary>
    /// <param name="source">SDK 挂载项。</param>
    /// <returns>挂载投影。</returns>
    private static ContainerMountDetail MapMount(MountPoint source) => new(
        Type: source.Type ?? String.Empty,
        Source: source.Source ?? String.Empty,
        Destination: source.Destination ?? String.Empty,
        ReadWrite: source.RW);

    /// <summary>
    /// 投影网络接入信息。
    /// </summary>
    /// <param name="source">SDK 网络字典（键为网络名）。</param>
    /// <returns>网络投影列表；未接入任何网络时为空列表。</returns>
    private static IReadOnlyList<ContainerNetworkDetail> MapNetworks(IDictionary<string, EndpointSettings>? source) =>
        source is null
            ? []
            : [.. source.Select(pair => new ContainerNetworkDetail(
                Name: pair.Key,
                IpAddress: pair.Value?.IPAddress ?? global::System.String.Empty,
                Gateway: pair.Value?.Gateway ?? global::System.String.Empty,
                MacAddress: pair.Value?.MacAddress ?? global::System.String.Empty))];

    /// <summary>
    /// 把 Docker 时间戳解析成 <see cref="DateTimeOffset"/>。
    /// </summary>
    /// <param name="value">时间戳文本。</param>
    /// <returns>解析成功且是真实时间时返回该时刻；否则返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>Docker 用 <c>0001-01-01T00:00:00Z</c> 表示「未启动 / 未结束」。直接返回这个时刻，
    /// 前端会渲染出「0001 年 1 月 1 日」这种明显是 bug 的展示，因此按 <see langword="null"/> 处理。</para>
    /// <para><b>不能用 <c>DateTimeOffset.MinValue</c> 判断</b>：时区偏移参与比较，
    /// <c>MinValue</c> 在 UTC+8 下与 <c>0001-01-01T00:00:00Z</c> 并不相等。这里比较年份，与时区无关。</para>
    /// </remarks>
    private static DateTimeOffset? ParseTimestamp(string? value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
            out var parsed) && parsed.Year > 1
            ? parsed
            : null;

    /// <summary>
    /// 把 SDK 的 <see cref="DateTime"/> 统一成 UTC 时刻。
    /// </summary>
    /// <param name="value">SDK 解析出的时间。</param>
    /// <returns>带时区的时刻。</returns>
    /// <remarks>
    /// Docker 的 JSON 里时间始终是 UTC，但 SDK 反序列化后 <see cref="DateTime.Kind"/> 可能是
    /// <see cref="DateTimeKind.Unspecified"/>（表现为「本地时间」）。按 UTC 解释它是唯一与协议一致的选择。
    /// </remarks>
    private static DateTimeOffset ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Local => new DateTimeOffset(value),
        _ => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)),
    };

    /// <summary>
    /// 同步收集日志块的 <see cref="IProgress{T}"/> 实现。
    /// </summary>
    /// <remarks>
    /// <para><b>为什么不用 <c>System.Progress&lt;string&gt;</c></b>：它把回调 <c>Post</c> 到线程池，
    /// 于是 <c>await GetContainerLogsAsync(...)</c> 返回时队列里可能还有没执行完的回调——
    /// 日志会偶尔缺尾巴，且缺在哪一次请求完全随机。同步实现没有这个时间窗。</para>
    /// <para><b>为什么可以不上锁</b>：SDK 在单条读取循环里顺序回调，不存在并发进入。
    /// 这是依赖库行为的前提，因此写在这里而不是靠猜。</para>
    /// <para><b>为什么逐块保存而不是拼成一个字符串</b>（0.5.0）：SDK 逐行回调且<b>不带换行符</b>，
    /// 拼起来会得到「所有日志挤成一行」。详见 <see cref="ContainerLogParser"/> 的说明。
    /// 保留分块才能让解析器把行切开。</para>
    /// </remarks>
    private sealed class LogCollector : IProgress<string>
    {
        private readonly List<string> _chunks = [];

        /// <summary>
        /// 已收集的字符数（用长度代替把内容整体取出来做统计，避免多一次大字符串分配）。
        /// </summary>
        public int Length
        {
            get
            {
                var total = 0;

                foreach (var chunk in _chunks)
                {
                    total += chunk.Length;
                }

                return total;
            }
        }

        /// <summary>
        /// 已收集的块（顺序与回调顺序一致）。
        /// </summary>
        public IReadOnlyList<string> Chunks => _chunks;

        /// <inheritdoc />
        public void Report(string value) => _chunks.Add(value);
    }
}

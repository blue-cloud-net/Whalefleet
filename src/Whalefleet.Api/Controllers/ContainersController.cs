using System.Globalization;
using System.Text.Json;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

using Whalefleet.Api.Configuration;
using Whalefleet.Api.Security;
using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Auditing;
using Whalefleet.Application.Abstractions.Realtime;
using Whalefleet.Application.Abstractions.Terminal;
using Whalefleet.Application.Common;
using Whalefleet.Application.Containers;
using Whalefleet.Application.Files;
using Whalefleet.Application.Images;
using Whalefleet.Core.Auditing;

namespace Whalefleet.Api.Controllers;

/// <summary>
/// 容器查询端点（**主机作用域**，任意已认证用户）。
/// </summary>
/// <remarks>
/// <para><b>路径里的 <c>{hostId}</c> 是本作用域的标志</b>：主机是否存在（<c>1300</c>）与当前用户能否看见它
/// （<c>1501</c>）由 <c>CurrentHostMiddleware</c> 在进入动作方法之前完成，因此控制器里看不到任何主机校验代码——
/// 不是漏了，而是在管道里做一次比在每个端点里各写一遍可靠。</para>
/// <para><b>为什么是 POST 而不是 GET</b>：与 <c>docs/api-spec.md</c> 的 RPC 风格一致。
/// 另外容器标识允许用名称（可能含 <c>/</c> 等字符），放请求体里不必操心路径转义。</para>
/// <para><b>失败路径全在下层</b>：容器不存在（<c>1401</c>）、主机不可达（<c>1301</c>）、
/// Docker 调用失败（<c>1402</c>）都由 <c>ContainerService</c> + <c>DockerErrorTranslator</c> 决定，
/// 控制器只负责「取输入 → 调用用例 → 包装成功响应」。</para>
/// </remarks>
[ApiController]
[Route("api/v1/hosts/{hostId}/containers")]
[Authorize]
public sealed class ContainersController : ControllerBase
{
    private readonly ContainerService _containers;
    private readonly ContainerUsageService _usage;
    private readonly IContainerLogProvider _logProvider;
    private readonly ContainerHealthService _health;
    private readonly ContainerTerminalService _terminals;
    private readonly ITerminalTokenService _terminalTokens;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditLogger _audit;
    private readonly TimeProvider _clock;
    private readonly ContainerTransferService _transfers;
    private readonly TransferService _transferJobs;
    private readonly DownloadTicketStore _tickets;
    private readonly FilesOptions _filesOptions;
    private readonly ContainerDefinitionService _definitions;
    private readonly ImageUpdateService _imageUpdates;

    /// <summary>
    /// 初始化容器查询控制器。
    /// </summary>
    /// <param name="containers">容器查询用例。</param>
    /// <param name="logProvider">容器日志流（下载端点用）。</param>
    /// <param name="health">容器健康与退出原因的批量查询。</param>
    /// <param name="terminals">交互式终端用例（授权 + 会话）。</param>
    /// <param name="terminalTokens">terminal token 签发。</param>
    /// <param name="currentUser">当前登录用户（终端令牌要绑定到人）。</param>
    /// <param name="audit">审计日志（敏感读留痕）。</param>
    /// <param name="clock">时间源（令牌过期时刻）。</param>
    /// <param name="transfers">容器导入导出用例（0.14.0）。</param>
    /// <param name="transferJobs">传输任务编排（0.14.0）。</param>
    /// <param name="tickets">下载票据登记表（0.14.0）。</param>
    /// <param name="filesOptions">文件传输配置（0.14.0）。</param>
    /// <param name="definitions">容器定义反向生成（0.14.0）。</param>
    /// <param name="imageUpdates">镜像更新用例（拉取并重建）。</param>
    /// <param name="usage">容器占用查询用例（0.19.0 容器使用状态页）。</param>
    /// <exception cref="ArgumentNullException">任一依赖为 <see langword="null"/>。</exception>
    public ContainersController(
        ContainerService containers,
        IContainerLogProvider logProvider,
        ContainerHealthService health,
        ContainerTerminalService terminals,
        ITerminalTokenService terminalTokens,
        ICurrentUser currentUser,
        IAuditLogger audit,
        TimeProvider clock,
        ContainerTransferService transfers,
        TransferService transferJobs,
        DownloadTicketStore tickets,
        IOptions<FilesOptions> filesOptions,
        ContainerDefinitionService definitions,
        ImageUpdateService imageUpdates,
        ContainerUsageService usage)
    {
        ArgumentNullException.ThrowIfNull(containers);
        ArgumentNullException.ThrowIfNull(logProvider);
        ArgumentNullException.ThrowIfNull(health);
        ArgumentNullException.ThrowIfNull(terminals);
        ArgumentNullException.ThrowIfNull(terminalTokens);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(transfers);
        ArgumentNullException.ThrowIfNull(transferJobs);
        ArgumentNullException.ThrowIfNull(tickets);
        ArgumentNullException.ThrowIfNull(filesOptions);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(imageUpdates);
        ArgumentNullException.ThrowIfNull(usage);

        _containers = containers;
        _logProvider = logProvider;
        _health = health;
        _terminals = terminals;
        _terminalTokens = terminalTokens;
        _currentUser = currentUser;
        _audit = audit;
        _transfers = transfers;
        _transferJobs = transferJobs;
        _tickets = tickets;
        _filesOptions = filesOptions.Value;
        _clock = clock;
        _definitions = definitions;
        _imageUpdates = imageUpdates;
        _usage = usage;
    }

    /// <summary>
    /// 列出主机上的容器。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">查询请求（是否含已停止、分页）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为当前页数据与总数。</returns>
    /// <response code="200">查询成功。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机不存在（<c>1300</c>）。</response>
    /// <response code="502">主机不可达（<c>1301</c>）。</response>
    [HttpPost("list")]
    [ProducesResponseType(typeof(ApiResult<ContainerListResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> ListAsync(
        string hostId,
        [FromBody] ListContainersRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _containers.ListAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(result));
    }

    /// <summary>
    /// 查询一台主机上的容器占用排名（0.19.0 容器使用状态页）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>
    /// 统一响应，<c>data</c> 为占用快照：<c>containers</c>（逐容器的 CPU % / 内存 / 网络速率，<b>已按筛选条件收敛</b>）、
    /// <c>sampledCount</c>（实际采样的容器数，采样范围口径）、<c>runningCount</c>（可见的运行中容器数，采样范围口径）、
    /// <c>matchedRunningCount</c>（命中筛选条件的可见运行中容器数）、
    /// <c>truncated</c>（是否因上限被截断）、<c>history</c>（短时采样历史，可为空数组）。
    /// </returns>
    /// <response code="200">查询成功。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机不存在（<c>1300</c>）。</response>
    /// <response code="502">主机不可达（<c>1301</c>）。</response>
    /// <remarks>
    /// <b>为什么是 POST 且无 Body</b>：与本项目的 RPC 风格一致（读操作也走 POST）。
    /// <br/>
    /// <b>为什么不可见的容器既不出现也不计数</b>：容器级权限过滤先于计数，
    /// 否则「这台机器上有几个看不见的容器」本身就是信息泄露。
    /// <br/>
    /// <b>为什么值可能是 null</b>：订阅刚建立时采样泵还没跑出第一帧 ⇒ 该容器显示「采集中」，
    /// 而不是 0，也不是「不可采集」。
    /// </remarks>
    [HttpPost("usage")]
    [ProducesResponseType(typeof(ApiResult<ContainerUsageResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> UsageAsync(
        string hostId,
        CancellationToken cancellationToken)
    {
        var request = await ReadUsageRequestAsync(this.HttpContext, cancellationToken).ConfigureAwait(false);

        var result = await _usage.GetAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(result));
    }

    /// <summary>
    /// 读取容器占用端点的**可选**请求体。
    /// </summary>
    /// <param name="context">HTTP 上下文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>请求体；没有可用请求体时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para><b>为什么不直接用 <c>[FromBody]</c></b>：这个端点历史上就是「无 Body 的 POST」，
    /// 既有调用方（脚本、监控、旧版前端）都在用它。用框架的 <c>[FromBody]</c> 绑定时，
    /// <b>没有 <c>Content-Type</c> 的请求会被判为「不支持的内容类型」而直接 400</b>——
    /// 那会把一批本来正常的调用打断。</para>
    /// <para><b>因此这里自己读</b>：没有内容、不是 JSON、或者 JSON 解析失败，
    /// 一律按「没有筛选条件」处理，与这个端点「从来就没有请求体契约」的历史保持一致。</para>
    /// </remarks>
    private static async Task<ContainerUsageRequest?> ReadUsageRequestAsync(
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength == 0)
        {
            return null;
        }

        if (!context.Request.HasJsonContentType())
        {
            return null;
        }

        try
        {
            return await context.Request
                .ReadFromJsonAsync<ContainerUsageRequest>(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException)
        {
            // 请求体坏了 ⇒ 当作没有筛选条件，而不是让整个页面 400
            return null;
        }
    }

    /// <summary>
    /// 查询容器详情。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">查询请求（容器标识）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为容器详情。</returns>
    /// <response code="200">查询成功。</response>
    /// <response code="400">容器标识为空（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    [HttpPost("inspect")]
    [ProducesResponseType(typeof(ApiResult<ContainerDetail>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> InspectAsync(
        string hostId,
        [FromBody] InspectContainerRequest request,
        CancellationToken cancellationToken)
    {
        var detail = await _containers.InspectAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(detail));
    }

    /// <summary>
    /// Returns the original Docker inspect JSON for one container.
    /// </summary>
    [HttpPost("inspect-raw")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(typeof(JsonElement), StatusCodes.Status200OK)]
    public async Task<IActionResult> InspectRawAsync(
        string hostId, [FromBody] InspectContainerRequest request, CancellationToken cancellationToken)
    {
        var json = await _containers.InspectRawAsync(hostId, request, cancellationToken).ConfigureAwait(false);
        return new JsonResult(json, _rawInspectJsonOptions);
    }

    private static readonly JsonSerializerOptions _rawInspectJsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// 批量查询容器健康状态与退出原因（列表健康列的数据源）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">请求（容器标识列表，最多 100 项）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>
    /// 统一响应，<c>data.items</c> 为查到的容器健康信息；<b>查不到的容器直接缺席</b>
    /// （多半是被删掉了，前端显示「—」）。
    /// </returns>
    /// <response code="200">查询成功（部分容器查不到也是 200）。</response>
    /// <response code="400">列表为空、含空白项或超过 100 项（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机不存在（<c>1300</c>）。</response>
    /// <response code="502">主机不可达（<c>1301</c>）。</response>
    /// <remarks>
    /// <b>为什么不塞进 <c>list</c></b>：容器列表接口不返回健康与重启计数，取它们只能逐个 inspect；
    /// 而列表每 5 秒刷新一次，若把 N 次 inspect 绑进列表，刷新成本会被放大 N 倍。
    /// 拆成独立端点后，界面可以按「只在这一页、且健康列开着」时才去查。
    /// </remarks>
    [HttpPost("health")]
    [ProducesResponseType(typeof(ApiResult<ContainerHealthResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> HealthAsync(
        string hostId,
        [FromBody] ContainerHealthRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _health.GetAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(result));
    }

    /// <summary>
    /// 申请一个打开交互式终端用的短时令牌。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">终端请求（容器标识、可选 shell / 命令 / 尺寸）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为 <see cref="ContainerTerminalTokenResult"/>。</returns>
    /// <response code="200">签发成功（令牌 5 分钟内有效，仅用于 <c>/ws</c> 终端握手）。</response>
    /// <response code="400">容器标识为空、shell 不在白名单、命令超长或被禁用（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）或缺 <c>container.write</c>（<c>1502</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="409">容器未运行或已暂停（<c>1404</c>）。</response>
    /// <remarks>
    /// <para><b>为什么令牌要单独签发，而不是 WebSocket 直接用 access token</b>：
    /// 浏览器建立 WebSocket 时不能自定义请求头，令牌只能进 URL，而 URL 会进访问日志、
    /// 反代日志与浏览器历史。把 15 分钟的 access token 放进去等于把整个 API 的钥匙抄在门口。</para>
    /// <para><b>为什么把能诊断的错误放在这一步</b>：WebSocket 握手失败时前端只拿到一个
    /// <c>close</c> 事件（通常还是 1006），看不到状态码。因此「容器不存在 / 未运行 / 没权限」
    /// 必须在本端点暴露——用户点开面板看到的是具体原因，而不是"连接失败"。</para>
    /// <para><b>权限是 <c>container.write</c></b>：能进容器就等于能改容器里的任何东西，
    /// 因此读权限（<c>container.read</c>）不足以免责。</para>
    /// </remarks>
    [HttpPost("terminal-token")]
    [ProducesResponseType(typeof(ApiResult<ContainerTerminalTokenResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateTerminalTokenAsync(
        string hostId,
        [FromBody] ContainerTerminalRequest request,
        CancellationToken cancellationToken)
    {
        var userId = _currentUser.UserId
            ?? throw BusinessException.Unauthenticated("签发终端令牌需要已登录用户");

        var target = await _terminals
            .AuthorizeAsync(hostId, userId, request, cancellationToken)
            .ConfigureAwait(false);

        var token = _terminalTokens.Create(
            new TerminalSessionGrant(
                userId,
                target.HostName,
                target.ContainerId,
                target.Shell,
                target.Command,
                Guid.TryParse(this.User.FindFirst(JwtClaimNames.SessionId)?.Value, out var sessionId)
                    ? sessionId
                    : null),
            _clock.GetUtcNow().UtcDateTime);

        return this.Ok(ApiResults.Ok(new ContainerTerminalTokenResult(token.Value, token.ExpiresAt)));
    }

    /// <summary>
    /// 读取容器日志（一次性返回，结构化行数组）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">日志请求（容器标识、行数、起止时间等）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为日志行。</returns>
    /// <response code="200">读取成功。</response>
    /// <response code="400">容器标识为空或 <c>tail</c> 越界（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="408">读取超时（<c>1403</c>）。</response>
    [HttpPost("logs")]
    [ProducesResponseType(typeof(ApiResult<ContainerLogsResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status408RequestTimeout)]
    public async Task<IActionResult> LogsAsync(
        string hostId,
        [FromBody] ContainerLogsRequest request,
        CancellationToken cancellationToken)
    {
        var logs = await _containers.GetLogsAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(logs));
    }

    /// <summary>
    /// 下载容器日志（<b>纯文本流</b>，不受行数上限约束）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">下载请求（容器标识、起始时间等）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>文本流（<c>text/plain</c> + <c>Content-Disposition</c>）。</returns>
    /// <response code="200">下载流已开始。</response>
    /// <response code="400">容器标识为空（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <remarks>
    /// <para><b>为什么不是 ApiResult</b>：这是文件下载，不是业务数据。
    /// 成功时返回 <c>text/plain</c>，失败时返回 JSON 的 <c>ApiResult</c>——
    /// 客户端按 <c>Content-Type</c> 分辨即可，两条路径的错误码口径保持一致。</para>
    /// <para><b>为什么不受 <c>tail</c> 上限约束</b>：<c>tail</c> 上限约束的是<b>界面首屏</b>的
    /// 响应体大小；下载的语义是「把完整日志拿走」，
    /// 用上限卡住它等于给用户一份被静默截断的文件——那比不给下载更糟。</para>
    /// <para><b>为什么逐行写而不是先读进内存</b>：容器日志可能有几百 MB，
    /// 一次性读进内存会把服务的内存吃光。逐行写并 flush，内存占用与日志大小无关。</para>
    /// </remarks>
    [HttpPost("logs/download")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    public async Task DownloadLogsAsync(
        string hostId,
        [FromBody] DownloadContainerLogsRequest request,
        CancellationToken cancellationToken)
    {
        var containerId = request.ContainerId?.Trim();

        if (String.IsNullOrWhiteSpace(containerId))
        {
            throw new ArgumentException("容器标识不能为空。", nameof(request));
        }

        containerId = await _containers
            .AuthorizeReadAsync(hostId, containerId, cancellationToken)
            .ConfigureAwait(false);
        this.Response.ContentType = "text/plain; charset=utf-8";
        this.Response.Headers.ContentDisposition = BuildContentDisposition(containerId);

        // 敏感读：日志里常含内部地址、错误堆栈甚至粘贴进去的凭据。
        // 在开始写正文**之前**记（写完再记就晚了——客户端可能已经拿到整个文件）。
        await _audit.RecordAsync(
            new AuditLogDraft
            {
                Category = AuditCategory.Activity,
                Action = AuditActions.ContainerLogsDownload,
                Outcome = AuditOutcome.Success,
                HostName = hostId,
                TargetType = AuditTargetTypes.Container,
                TargetId = containerId,
                TargetName = containerId,
                Detail = $"起始时间={request.Since?.ToString(CultureInfo.InvariantCulture) ?? "不限"}；含 stderr={request.IncludeStderr ?? true}",
            },
            cancellationToken).ConfigureAwait(false);

        await foreach (var line in _logProvider
            .ExportLogsAsync(hostId, containerId, request.Since, request.IncludeStderr ?? true, cancellationToken)
            .ConfigureAwait(false))
        {
            // 每行补一个换行符：SDK 的逐行回调**不带**行尾换行符
            // （见 ContainerLogParser 的说明），不补的话整个文件会挤成一行。
            await this.Response.WriteAsync(line, cancellationToken).ConfigureAwait(false);
            await this.Response.WriteAsync("\n", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 构造下载用的 <c>Content-Disposition</c>。
    /// </summary>
    /// <param name="containerId">容器标识。</param>
    /// <returns>头部值。</returns>
    /// <remarks>
    /// <b>为什么用 <c>FileNameStar</c></b>：容器名可能含中文，而 HTTP 头只允许 ASCII。
    /// <c>FileNameStar</c>（RFC 5987）专门解决这个：给出一个 ASCII 兜底名，
    /// 浏览器优先用 <c>filename*</c> 里的 UTF-8 名。
    /// 只写 <c>filename</c> 的话，中文容器名会变成一串乱码。
    /// </remarks>
    private static string BuildContentDisposition(string containerId)
    {
        var safeId = String.Concat(containerId.Select(character =>
            Char.IsAsciiLetterOrDigit(character) || character is '-' or '_' ? character : '_'));

        if (safeId.Length == 0)
        {
            safeId = "container";
        }

        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var fileName = $"{safeId}-{stamp}.log";

        return $"attachment; filename=\"{fileName}\"; filename*=UTF-8''{Uri.EscapeDataString(fileName)}";
    }

    /// <summary>
    /// 创建容器（仅创建，不自动启动）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">创建请求（精选字段；详见 <c>docs/api-spec.md</c>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为新容器 ID 与守护进程提示。</returns>
    /// <response code="200">创建成功（**不**代表容器已启动）。</response>
    /// <response code="400">字段非法（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或镜像（<c>1401</c>）不存在。</response>
    [HttpPost("create")]
    [ProducesResponseType(typeof(ApiResult<ContainerCreatedResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreateAsync(
        string hostId,
        [FromBody] CreateContainerRequest request,
        CancellationToken cancellationToken)
    {
        var created = await _containers.CreateAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(created));
    }

    /// <summary>
    /// 启动容器。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">启动请求（容器标识）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应（无 <c>data</c> 字段）。</returns>
    /// <response code="200">启动成功（已在运行的容器同样返回 200）。</response>
    /// <response code="400">容器标识为空（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    [HttpPost("start")]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> StartAsync(
        string hostId,
        [FromBody] StartContainerRequest request,
        CancellationToken cancellationToken)
    {
        await _containers.StartAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok());
    }

    /// <summary>
    /// 停止容器（先 SIGTERM，等待超时后 SIGKILL）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">停止请求（容器标识、等待秒数）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应（无 <c>data</c> 字段）。</returns>
    /// <response code="200">停止成功（已停止的容器同样返回 200）。</response>
    /// <response code="400">容器标识为空或 <c>waitSeconds</c> 越界（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="408">停止超时（<c>1403</c>）。</response>
    [HttpPost("stop")]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status408RequestTimeout)]
    public async Task<IActionResult> StopAsync(
        string hostId,
        [FromBody] StopContainerRequest request,
        CancellationToken cancellationToken)
    {
        await _containers.StopAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok());
    }

    /// <summary>
    /// 重启容器。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">重启请求（容器标识）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应（无 <c>data</c> 字段）。</returns>
    /// <response code="200">重启成功。</response>
    /// <response code="400">容器标识为空（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    [HttpPost("restart")]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RestartAsync(
        string hostId,
        [FromBody] RestartContainerRequest request,
        CancellationToken cancellationToken)
    {
        await _containers.RestartAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok());
    }

    /// <summary>
    /// 删除容器（**不**连带删除数据卷）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">删除请求（容器标识、是否强制）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应（无 <c>data</c> 字段）。</returns>
    /// <response code="200">删除成功。</response>
    /// <response code="400">容器标识为空（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="409">容器正在运行且未指定 <c>force</c>（<c>1404</c>）。</response>
    [HttpPost("remove")]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RemoveAsync(
        string hostId,
        [FromBody] RemoveContainerRequest request,
        CancellationToken cancellationToken)
    {
        await _containers.RemoveAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok());
    }

    /// <summary>
    /// 终止容器（等价于 <c>docker kill</c>：直接把信号送到容器主进程，不等优雅退出）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">终止请求（容器标识、可选信号）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应（无 <c>data</c> 字段）。</returns>
    /// <response code="200">终止成功。</response>
    /// <response code="400">容器标识为空或信号非法（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="409">容器未运行（<c>1404</c>）。</response>
    /// <response code="502">主机不可达（<c>1301</c>）。</response>
    /// <remarks>
    /// <b>信号省略时由守护进程取默认值</b>（SIGKILL），服务端不写死——
    /// 写死会在守护进程改默认值时静默跑偏。
    /// </remarks>
    [HttpPost("kill")]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> KillAsync(
        string hostId,
        [FromBody] KillContainerRequest request,
        CancellationToken cancellationToken)
    {
        await _containers.KillAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok());
    }

    /// <summary>
    /// 暂停容器（等价于 <c>docker pause</c>）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">暂停请求（容器标识）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应（无 <c>data</c> 字段）。</returns>
    /// <response code="200">暂停成功（<b>已处于暂停状态同样返回 200</b>）。</response>
    /// <response code="400">容器标识为空（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="409">容器未运行（<c>1404</c>）。</response>
    /// <response code="502">主机不可达（<c>1301</c>）。</response>
    /// <remarks>
    /// <b>暂停 ≠ 停止</b>：容器进程仍在，只是不再占用 CPU；
    /// 它仍占着映射的端口与挂载的卷。
    /// </remarks>
    [HttpPost("pause")]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> PauseAsync(
        string hostId,
        [FromBody] PauseContainerRequest request,
        CancellationToken cancellationToken)
    {
        await _containers.PauseAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok());
    }

    /// <summary>
    /// 恢复容器（等价于 <c>docker unpause</c>）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">恢复请求（容器标识）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应（无 <c>data</c> 字段）。</returns>
    /// <response code="200">恢复成功（<b>未处于暂停状态同样返回 200</b>）。</response>
    /// <response code="400">容器标识为空（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="409">容器未运行（<c>1404</c>）。</response>
    /// <response code="502">主机不可达（<c>1301</c>）。</response>
    /// <remarks>
    /// <b>与「启动」不是一回事</b>：本端点只解除<b>暂停</b>，容器随即继续跑；
    /// <c>start</c> 是把<b>已停止</b>的容器跑起来。
    /// </remarks>
    [HttpPost("resume")]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> ResumeAsync(
        string hostId,
        [FromBody] ResumeContainerRequest request,
        CancellationToken cancellationToken)
    {
        await _containers.ResumeAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok());
    }

    /// <summary>
    /// 重建容器（<b>等价于「编辑并重建」</b>，容器 ID 会变）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">重建请求（容器标识、可选新配置、是否启动）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为新容器 ID、名称、被让位的旧容器 ID 与运行状态。</returns>
    /// <response code="200">重建成功；<c>replacedContainerId</c> 指向保留着的旧容器。</response>
    /// <response code="400">容器标识为空或配置字段非法（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="409">无法为旧容器找到空闲的让位名（<c>1404</c>）。</response>
    /// <response code="502">主机不可达（<c>1301</c>）。</response>
    /// <remarks>
    /// <b>界面必须把「会重建容器」写在二次确认里</b>：旧容器不会被删除，
    /// 而是改名成 <c>whalefleet-replaced-*</c> 保留——那是回滚的后手。
    /// </remarks>
    [HttpPost("recreate")]
    [ProducesResponseType(typeof(ApiResult<ContainerRecreatedResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> RecreateAsync(
        string hostId,
        [FromBody] RecreateContainerRequest request,
        CancellationToken cancellationToken)
    {
        var recreated = await _containers.RecreateAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(recreated));
    }

    /// <summary>
    /// 拉取容器所用镜像的最新版本并重建容器（镜像更新的「处置」动作）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">更新请求（容器标识列表，每批最多 100 个）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为逐个容器的结果（成功 / 失败 / 跳过）。</returns>
    /// <response code="200">处理完成；逐个容器的成败见 <c>data</c>。</response>
    /// <response code="400">容器标识为空或数量超限（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）或无权操作该容器（<c>1502</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="502">主机不可达（<c>1301</c>）。</response>
    /// <remarks>
    /// <para><b>逐个容器给结果，而不是整批一个状态</b>：一批容器里往往只有一个拉取失败
    /// （比如那个仓库要认证）。整批报失败，用户得自己一个个试；整批报成功，
    /// 剩下那个其实没更新的容器会被蒙在鼓里。</para>
    /// <para><b>界面必须把「会重建容器」写在二次确认里</b>：容器 ID 会变、
    /// 旧容器被改名成 <c>whalefleet-replaced-*</c> 保留（回滚的后手）。</para>
    /// </remarks>
    [HttpPost("update-image")]
    [ProducesResponseType(typeof(ApiResult<IReadOnlyList<ContainerImageUpdateApplyResult>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> UpdateImageAsync(
        string hostId,
        [FromBody] UpdateContainerImagesRequest request,
        CancellationToken cancellationToken)
    {
        if (request?.ContainerIds is not { Count: > 0 and <= 100 } ids || ids.Any(String.IsNullOrWhiteSpace))
            throw new BusinessException(ErrorCodes.ValidationFailed, "containerIds 必须包含 1 至 100 个容器 ID");

        var results = await _imageUpdates
            .UpdateContainersAsync(hostId, ids.Distinct(StringComparer.Ordinal).ToArray(), cancellationToken)
            .ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(results));
    }

    /// <summary>
    /// 重命名容器。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">重命名请求（容器标识、新名称）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为容器 ID 与新名称。</returns>
    /// <response code="200">重命名成功。</response>
    /// <response code="400">容器标识为空或名称非法（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="409">新名称已被占用（<c>1404</c>）。</response>
    [HttpPost("rename")]
    [ProducesResponseType(typeof(ApiResult<ContainerRenamedResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RenameAsync(
        string hostId,
        [FromBody] RenameContainerRequest request,
        CancellationToken cancellationToken)
    {
        var renamed = await _containers.RenameAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(renamed));
    }

    /// <summary>
    /// 热更新容器的重启策略与资源限制（**只支持守护进程真能热改的字段**）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">更新请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为<b>更新后</b>实际生效的值。</returns>
    /// <response code="200">更新成功。</response>
    /// <response code="400">容器标识为空、全省略或字段非法（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <remarks>
    /// 镜像、端口、环境变量、挂载、网络**不在本端点能力范围内**——Docker 不支持热改它们，
    /// 改了就得重建容器。返回的是更新后的真实值，前端据此刷新而不是按请求值回显。
    /// </remarks>
    [HttpPost("update")]
    [ProducesResponseType(typeof(ApiResult<ContainerUpdatedResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateAsync(
        string hostId,
        [FromBody] UpdateContainerRequest request,
        CancellationToken cancellationToken)
    {
        var updated = await _containers.UpdateAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(updated));
    }

    /// <summary>
    /// 复制容器：按原容器配置新建一个兄弟容器（**原容器不受影响**）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">复制请求（源容器、新名称、是否启动）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为新容器 ID、名称与提示。</returns>
    /// <response code="200">复制成功（原容器保持原状）。</response>
    /// <response code="400">容器标识为空或名称非法（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或源容器（<c>1401</c>）不存在。</response>
    /// <response code="409">名称持续冲突（<c>1404</c>）。</response>
    /// <remarks>
    /// 默认名是「原名 + <c>-copy</c>」，被占用时自动追加 <c>-2</c> / <c>-3</c>，
    /// 因此连点两次不会失败。原容器不会被停止、改名或删除。
    /// </remarks>
    [HttpPost("duplicate")]
    [ProducesResponseType(typeof(ApiResult<ContainerRecreatedResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DuplicateAsync(
        string hostId,
        [FromBody] DuplicateContainerRequest request,
        CancellationToken cancellationToken)
    {
        var duplicated = await _containers.DuplicateAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(duplicated));
    }

    /// <summary>
    /// 为已存在容器追加挂载（⚠️ <b>会重建容器</b>，容器 ID 会变）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">追加挂载请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为新容器 ID、被让位的旧容器 ID 与运行状态。</returns>
    /// <response code="200">重建成功；<c>replacedContainerId</c> 指向保留着的旧容器。</response>
    /// <response code="400">容器标识为空、挂载为空或目标路径重复（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="409">无法为旧容器找到空闲的让位名（<c>1404</c>）。</response>
    /// <remarks>
    /// <b>界面必须把「会重建容器」写在二次确认里</b>：Docker 没有给运行中容器加挂载的接口，
    /// 只能重建。旧容器不会被删除，而是改名成 <c>whalefleet-replaced-*</c> 保留——
    /// 那是回滚的后手，用户确认新容器没问题后可以自己删。
    /// </remarks>
    [HttpPost("add-volumes")]
    [ProducesResponseType(typeof(ApiResult<ContainerRecreatedResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AddVolumesAsync(
        string hostId,
        [FromBody] AddContainerVolumesRequest request,
        CancellationToken cancellationToken)
    {
        var recreated = await _containers.AddVolumesAsync(hostId, request, cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(recreated));
    }

    /// <summary>
    /// 导出容器文件系统为 tar（等价 <c>docker export</c>，**后台任务**）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">导出请求（容器标识）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为任务标识与状态。</returns>
    /// <response code="200">已受理（导出在后台执行）。</response>
    /// <response code="400">容器标识为空（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机不存在（<c>1300</c>）。</response>
    /// <remarks>
    /// <para><b>导出内容不含挂载卷</b>：Docker 的 <c>export</c> 导出的是容器的可写层，
    /// 卷在产物里只是个空目录（实测）。界面必须写明这一点——
    /// 否则用户会以为「备份全了」，而卷里的数据其实没被带走。</para>
    /// <para><b>需要容器读权限</b>：导出是读操作。</para>
    /// </remarks>
    [HttpPost("export")]
    [ProducesResponseType(typeof(ApiResult<StartExportResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ExportAsync(
        string hostId,
        [FromBody] StartExportRequest request,
        CancellationToken cancellationToken)
    {
        var resourceId = request.ResourceId?.Trim();

        if (String.IsNullOrWhiteSpace(resourceId))
        {
            throw new ArgumentException("容器标识不能为空。", nameof(request));
        }

        // ⚠️ 容器授权必须在这里做（请求期有登录用户）。
        // 导出实际跑在后台线程里，那里 ICurrentUser 是空的——
        // 在那里判权限会一律失败，症状是「一发起导出就 1502」。
        // AuthorizeReadAsync 同时把短 ID / 名字解析成规范 ID。
        var canonicalId = await _containers
            .AuthorizeReadAsync(hostId, resourceId, cancellationToken)
            .ConfigureAwait(false);

        var jobId = request.ProgressToken?.Trim();

        if (String.IsNullOrWhiteSpace(jobId))
        {
            jobId = Guid.NewGuid().ToString("N");
        }

        var result = _transferJobs.StartExport(
            hostId,
            TransferOperations.ContainerExport,
            canonicalId,
            jobId,
            canonicalId);

        return this.Ok(ApiResults.Ok(result));
    }

    /// <summary>
    /// 查询容器导出任务的状态。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">状态查询请求（任务标识）。</param>
    /// <returns>统一响应，<c>data</c> 为任务状态（完成时含下载地址）。</returns>
    /// <response code="200">查询成功。</response>
    /// <response code="400">任务标识为空（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机不存在（<c>1300</c>）或任务不存在（<c>1410</c>）。</response>
    [HttpPost("export/status")]
    [ProducesResponseType(typeof(ApiResult<TransferJobStatusResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    public IActionResult ExportStatusAsync(
        string hostId,
        [FromBody] TransferJobStatusRequest request)
    {
        var jobId = request.JobId?.Trim();

        if (String.IsNullOrWhiteSpace(jobId))
        {
            throw new ArgumentException("任务标识不能为空。", nameof(request));
        }

        var status = _transferJobs.GetStatus(jobId);

        if (status is null)
        {
            throw new BusinessException(
                ErrorCodes.TransferJobNotFound,
                $"导出任务「{jobId}」不存在或已过期");
        }

        return this.Ok(ApiResults.Ok(status));
    }

    /// <summary>
    /// 凭下载票据取走容器导出产物（**匿名端点**，票据即凭证）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）；仅用于路径一致性，不承担鉴权职责。</param>
    /// <param name="token">下载票据。</param>
    /// <returns>文件流（<c>application/x-tar</c> + <c>Content-Disposition</c>）。</returns>
    /// <response code="200">下载流已开始。</response>
    /// <response code="410">票据无效或已过期（<c>1408</c>）。</response>
    [HttpGet("download")]
    [AllowAnonymous]
    [DownloadTicket]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status410Gone)]
    public IActionResult DownloadAsync(
        string hostId,
        [FromQuery] string? token)
    {
        var ticket = _tickets.Resolve(token, DateTime.UtcNow);

        if (ticket is null)
        {
            throw new BusinessException(
                ErrorCodes.DownloadTicketInvalid,
                "下载票据无效或已过期，请重新发起导出。");
        }

        if (!System.IO.File.Exists(ticket.FilePath))
        {
            throw new BusinessException(
                ErrorCodes.DownloadTicketInvalid,
                "导出产物已不存在，请重新发起导出。");
        }

        return this.PhysicalFile(
            ticket.FilePath,
            "application/x-tar",
            ticket.FileName,
            enableRangeProcessing: true);
    }

    /// <summary>
    /// 导入容器文件系统为镜像（等价 <c>docker import</c>，**原始请求体**）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="repository">镜像仓库名（可空）。</param>
    /// <param name="tag">镜像标签（可空）。</param>
    /// <param name="message">提交说明（可空）。</param>
    /// <param name="changes">额外的 Dockerfile 指令（可空，重复传）。</param>
    /// <param name="body">tar 流（请求体）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为导入结果。</returns>
    /// <response code="200">导入成功。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）。</response>
    /// <response code="404">主机不存在（<c>1300</c>）。</response>
    /// <response code="413">上传体积超过上限（<c>1407</c>）。</response>
    /// <response code="500">导入失败（<c>1402</c>）。</response>
    /// <response code="502">主机不可达（<c>1301</c>）。</response>
    /// <remarks>
    /// <para><b>导入只带文件系统</b>：tar 里没有 CMD / ENTRYPOINT / ENV / 端口 / 挂载，
    /// 因此导入出来的镜像<b>不能按原样运行</b>。想要一个能直接跑的镜像请用 commit。</para>
    /// </remarks>
    [HttpPost("import")]
    [Consumes("application/octet-stream")]
    [DisableRequestSizeLimit]
    [ProducesResponseType(typeof(ApiResult<ContainerImportResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> ImportAsync(
        string hostId,
        [FromQuery] string? repository,
        [FromQuery] string? tag,
        [FromQuery] string? message,
        [FromQuery] string[]? changes,
        [FromBody] Stream body,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);

        var limit = await ResourceUploadLimit
            .GetAsync(this.HttpContext, _filesOptions.MaxUploadBytes, cancellationToken)
            .ConfigureAwait(false);
        ResourceUploadLimit.EnsureLength(this.Request.ContentLength ?? 0, limit);
        await using var limited = new LimitedReadStream(body, limit);

        var result = await _transfers
            .ImportAsync(hostId, limited, repository, tag, message, changes, cancellationToken)
            .ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(result));
    }

    /// <summary>
    /// 把容器当前状态提交为镜像（等价 <c>docker commit</c>）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">提交请求（容器标识、镜像名、说明等）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为新镜像 ID 与名字。</returns>
    /// <response code="200">提交成功。</response>
    /// <response code="400">容器标识或镜像名为空（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）或缺写权限（<c>1502</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="500">提交失败（<c>1402</c>）。</response>
    /// <response code="502">主机不可达（<c>1301</c>）。</response>
    /// <remarks>
    /// <para><b>它会固化临时改动</b>：容器里临时装的东西、临时改的配置都会被写进镜像，
    /// 而且<b>不可逆</b>。因此界面上的二次确认必须说明这一点。</para>
    /// <para><b>它需要两个权限</b>：容器的写权限（读它的状态）+ 镜像的写权限（造新镜像）。
    /// 只查容器权限会让「只能改容器」的用户凭空多出「造镜像」的能力。</para>
    /// </remarks>
    [HttpPost("commit")]
    [ProducesResponseType(typeof(ApiResult<CommitContainerResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> CommitAsync(
        string hostId,
        [FromBody] CommitContainerRequest request,
        CancellationToken cancellationToken)
    {
        var containerId = request.ContainerId?.Trim();
        var repository = request.Repository?.Trim();

        if (String.IsNullOrWhiteSpace(containerId))
        {
            throw new ArgumentException("容器标识不能为空。", nameof(request));
        }

        if (String.IsNullOrWhiteSpace(repository))
        {
            throw new ArgumentException("镜像仓库名不能为空。", nameof(request));
        }

        var imageId = await _transfers.CommitAsync(
            hostId,
            containerId,
            repository,
            request.Tag?.Trim(),
            request.Comment,
            request.Author,
            request.Pause ?? true,
            request.Changes,
            cancellationToken).ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(new CommitContainerResult(
            imageId,
            repository,
            request.Tag?.Trim() ?? "latest")));
    }

    /// <summary>
    /// 生成容器的可复制定义（<c>docker run</c> 命令或 compose 片段）。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">生成请求（容器标识与格式）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>统一响应，<c>data</c> 为格式与生成结果。</returns>
    /// <response code="200">生成成功。</response>
    /// <response code="400">容器标识为空或格式不受支持（<c>1000</c>）。</response>
    /// <response code="401">未认证（<c>1100</c> / <c>1101</c>）。</response>
    /// <response code="403">无权访问该主机（<c>1501</c>）或容器（<c>1502</c>）。</response>
    /// <response code="404">主机（<c>1300</c>）或容器（<c>1401</c>）不存在。</response>
    /// <response code="502">主机不可达（<c>1301</c>）或 Docker 调用失败（<c>1402</c>）。</response>
    /// <remarks>
    /// <para><b>为什么是 POST 而不是 GET</b>：与其它「读」端点一致——本项目的 API 是 RPC 风格，
    /// 查询条件一律走请求体（<c>containerId</c> 里有 <c>sha256:</c>，放路径要处理编码）。</para>
    /// <para><b>生成结果里含明文环境变量</b>：界面必须提示「这份文本含配置里的敏感值」，
    /// 与详情页对 <c>env</c> 的处理同口径。</para>
    /// </remarks>
    [HttpPost("run-command")]
    [ProducesResponseType(typeof(ApiResult<ContainerRunSpec>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResult), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> RunCommandAsync(
        string hostId,
        [FromBody] BuildContainerRunSpecRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var spec = await _definitions
            .BuildAsync(hostId, request, cancellationToken)
            .ConfigureAwait(false);

        return this.Ok(ApiResults.Ok(spec));
    }
}

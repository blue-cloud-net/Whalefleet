using Microsoft.Extensions.DependencyInjection;

using Whalefleet.Api.Security;
using Whalefleet.Api.Terminal;
using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Agents;
using Whalefleet.Application.Common;
using Whalefleet.Core.Permissions;

namespace Whalefleet.Api.Middleware;

/// <summary>
/// 从路由值 <c>hostId</c> 解析「当前主机」，写入请求级的
/// <see cref="ICurrentHost"/>。
/// </summary>
/// <remarks>
/// <para><b>为什么在这解析而不是各控制器各解析一次</b>：主机作用域端点的路径形如
/// <c>/api/v1/hosts/{hostId}/...</c>，「这台主机存在吗」「这个人有权用它吗」对它们全部成立。
/// 放在中间件里做，未知主机统一变成 <c>1300</c>/404、无权限统一变成 <c>1501</c>/403，
/// 控制器可以直接信任路径里的 <c>hostId</c>，不必各自重复一遍校验。</para>
/// <para><b>代价</b>：主机作用域的每个请求多一次按主机名的查询（<c>ux_hosts_name</c> 唯一索引命中）。
/// 与后续真正的 Docker 调用相比可以忽略；若 0.1.0 的权限校验需要复用实体，再考虑把实体本身缓存到
/// 请求级。</para>
/// <para><b>全局作用域不受影响</b>：没有 <c>{hostId}</c> 路由段时 <c>HostId</c> 保持
/// <see langword="null"/>，这正是「无主机上下文」的语义（不是错误）。</para>
/// <para><b>管道位置</b>：必须在路由匹配之后（否则读不到路由值）、在端点之前。当前实现里
/// 由 <c>Program.cs</c> 放在 <c>UseAuthentication()</c> 之后——
/// 这样权限判定能直接读 <c>HttpContext.User</c>。</para>
/// </remarks>
internal sealed class CurrentHostMiddleware
{
    /// <summary>
    /// 主机作用域路由模板中的路由值键名。
    /// </summary>
    /// <remarks>
    /// 对外公开以便控制器路由模板与这里保持同一个字面量来源——
    /// 路径模板写 <c>{hostId}</c>、这里读 <c>"hostId"</c>，两处一旦拼错就会静默变成
    /// 「总是无主机上下文」，用常量至少让引用关系可见。
    /// </remarks>
    public const string RouteValueKey = "hostId";

    private readonly RequestDelegate _next;

    /// <summary>
    /// 初始化中间件。
    /// </summary>
    /// <param name="next">管道中的下一个中间件。</param>
    /// <exception cref="ArgumentNullException"><paramref name="next"/> 为 <see langword="null"/>。</exception>
    public CurrentHostMiddleware(RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);

        _next = next;
    }

    /// <summary>
    /// 解析当前主机、校验可见性，并继续管道。
    /// </summary>
    /// <param name="context">当前 HTTP 上下文。</param>
    /// <param name="currentHost">当前主机上下文的写入侧（从请求作用域解析）。</param>
    /// <param name="hosts">主机访问器（用于校验主机确实存在）。</param>
    /// <param name="currentUser">当前登录用户（权限判定的主体）。</param>
    /// <param name="permissions">权限判定。</param>
    /// <returns>表示异步操作的任务。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public async Task InvokeAsync(
        HttpContext context,
        ICurrentHostAccessor currentHost,
        IDockerHostAccessor hosts,
        ICurrentUser currentUser,
        IPermissionChecker permissions)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(currentHost);
        ArgumentNullException.ThrowIfNull(hosts);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(permissions);

        // ⚠️ /ws（0.8.0 的交互式终端）在这里是**匿名**请求：它用 terminal token 鉴权，
        // 而不是 access token，因此 HttpContext.User 没有任何身份。若照常往下走，
        // 下面那句 HasPermissionAsync(Guid.Empty, …) 必然为 false，
        // 结果是「一开终端就 1501」——而终端本身完全正常。
        //
        // 它的主机校验与 container.write 判定在端点内部自己做（见 ContainerTerminalEndpoint），
        // 不是"漏保护"，而是**换了一种凭证**。排除必须写在管道里、且只能排除这一个前缀。
        if (context.Request.Path.StartsWithSegments(TerminalRoutes.Prefix, StringComparison.OrdinalIgnoreCase))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        if (context.GetEndpoint()?.Metadata.GetMetadata<GlobalHostManagementAttribute>() is not null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // ⚠️ 凭票据下载文件的端点（0.14.0）在这里也是**匿名**请求：
        // 它用「一次性的短时票据」而不是 access token 鉴权，
        // 因此 HttpContext.User 没有任何身份。若照常往下走，
        // 下面那句 HasPermissionAsync(Guid.Empty, …) 必然为 false，
        // 结果是「点下载就 403」——而票据完全正确。
        //
        // 它的凭证校验在端点内部自己做（见 DownloadTicketStore.Resolve），
        // 不是「漏保护」，而是**换了一种凭证**。
        // 排除按**端点元数据**判定而不是按路径形状：漏标注的后果是「端点仍然受保护」
        // （fail-closed），而按路径判定漏改的后果是「端点意外裸奔」。
        if (context.GetEndpoint()?.Metadata.GetMetadata<DownloadTicketAttribute>() is not null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var hostId = context.GetRouteData().Values[RouteValueKey] as string;

        if (!String.IsNullOrWhiteSpace(hostId))
        {
            // 解析同时校验「主机存在」，失败抛 BusinessException(1300) → 全局异常中间件转 404。
            // 用库里的 Name 而不是原始路径片段：URL 里的大小写不应影响后续取值。
            var host = await hosts.ResolveAsync(hostId, context.RequestAborted).ConfigureAwait(false);

            // 可见性 = 在这台主机上是否有 host.read。挂在解析之后、端点之前：
            // 每个主机作用域端点自动受保护，不必各写一遍。
            // 未认证请求（UserId 为空）在这里会被当作无权限拒掉（fail-closed）；
            // 带 [Authorize] 的端点其实在更早的 UseAuthorization 就已经 401。
            //
            // ⚠️ 不具备 host.read 时报的是 1501（看不见这台机器）而不是 1502（缺某项操作权限）：
            // 对调用方而言「这台机器对我不可见」与「我能看但不能改」是两件不同的事，
            // 前端据此应该退回主机选择器，而不是弹一个「权限不足」。
            if (!await permissions
                    .HasPermissionAsync(
                        currentUser.UserId ?? Guid.Empty,
                        host.Id,
                        Permission.HostRead,
                        context.RequestAborted)
                    .ConfigureAwait(false))
            {
                throw new BusinessException(
                    ErrorCodes.HostForbidden,
                    $"无权访问主机「{host.Name}」，请联系管理员开通。");
            }

            currentHost.Set(host.Name);
            using var operation = context.RequestServices.GetService<HostOperations>()?.Begin(host.Id);
            using var lease = context.RequestServices.GetService<IAgentHostAccess>()?.Retain(host.Id);
            await _next(context).ConfigureAwait(false);
            return;
        }

        await _next(context).ConfigureAwait(false);
    }
}

/// <summary>
/// <see cref="CurrentHostMiddleware"/> 的管道注册扩展。
/// </summary>
/// <remarks>
/// 中间件本身是 <see langword="internal"/>（外部无需知道它），
/// 但管道注册必须是公开入口：集成测试要能按<b>与生产完全一样</b>的顺序把中间件接进管道，
/// 而不是另搞一套只在测试里存在的接线——那种「测试里一套、生产里一套」正是漏测的来源。
/// </remarks>
public static class CurrentHostMiddlewareExtensions
{
    /// <summary>
    /// 启用「从路由值解析当前主机」。需在 <c>UseRouting()</c> 之后、端点之前调用。
    /// </summary>
    /// <param name="app">应用构建器。</param>
    /// <returns>同一 <see cref="IApplicationBuilder"/> 实例，便于链式调用。</returns>
    public static IApplicationBuilder UseCurrentHost(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.UseMiddleware<CurrentHostMiddleware>();
    }
}

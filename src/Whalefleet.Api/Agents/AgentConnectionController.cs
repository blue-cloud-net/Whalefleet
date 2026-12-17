using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Whalefleet.Api.Errors;
using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Common;
using Whalefleet.Core.Hosts;
using Whalefleet.Infrastructure.Agents;

namespace Whalefleet.Api.Agents;

/// <summary>
/// Agent 主机的连接测试端点。
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/hosts/{hostId}/agent")]
public sealed class AgentConnectionController(IDockerHostAccessor hosts, AgentSessions sessions) : ControllerBase
{
    /// <summary>
    /// 试连 Agent 主机并返回当前连接状态。
    /// </summary>
    /// <param name="hostId">主机名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>连接状态。</returns>
    [HttpPost("connect")]
    public async Task<IActionResult> ConnectAsync(string hostId, CancellationToken cancellationToken)
    {
        var host = await hosts.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        if (host.Type != DockerHostType.Agent)
        {
            throw BusinessException.Validation("此主机未使用 Agent");
        }

        await hosts.GetClientAsync(hostId, cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(sessions.GetStatus(host)));
    }
}

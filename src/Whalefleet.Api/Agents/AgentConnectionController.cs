using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Whalefleet.Api.Errors;
using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Common;
using Whalefleet.Core.Hosts;
using Whalefleet.Infrastructure.Agents;

namespace Whalefleet.Api.Agents;

[ApiController]
[Authorize]
[Route("api/v1/hosts/{hostId}/agent")]
public sealed class AgentConnectionController(IDockerHostAccessor hosts, AgentSessions sessions) : ControllerBase
{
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

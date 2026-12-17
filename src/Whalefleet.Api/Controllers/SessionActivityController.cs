using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Common;

namespace Whalefleet.Api.Controllers;

/// <summary>
/// 维护用户主动活动时间。
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/auth/activity")]
public sealed class SessionActivityController(ISiteSettingsStore store, TimeProvider clock) : ControllerBase
{
    /// <summary>
    /// 在服务端记录当前会话的一次主动交互。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> RecordAsync(CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(this.User.FindFirst(JwtClaimNames.SessionId)?.Value, out var sessionId)
            || !await store.RecordSessionActivityAsync(sessionId, clock.GetUtcNow().UtcDateTime, cancellationToken)
                .ConfigureAwait(false))
        {
            throw new BusinessException(ErrorCodes.Unauthenticated, "登录态已过期，请重新登录");
        }

        return this.Ok(ApiResults.Ok());
    }
}

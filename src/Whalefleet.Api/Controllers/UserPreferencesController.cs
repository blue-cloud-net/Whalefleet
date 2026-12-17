using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Common;
using Whalefleet.Application.Preferences;

namespace Whalefleet.Api.Controllers;

/// <summary>
/// 当前用户的跨设备偏好。
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/me/preferences")]
public sealed class UserPreferencesController(
    ICurrentUser currentUser,
    IUserPreferencesStore preferences) : ControllerBase
{
    /// <summary>
    /// 读取当前用户的偏好。
    /// </summary>
    [HttpPost("get")]
    public async Task<IActionResult> GetAsync(CancellationToken cancellationToken)
    {
        var saved = await preferences.GetAsync(this.GetUserId(), cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(new { preferences = saved }));
    }

    /// <summary>
    /// 初始化或更新当前用户的偏好。
    /// </summary>
    [HttpPost("update")]
    public async Task<IActionResult> UpdateAsync(UserPreferencesUpdate update, CancellationToken cancellationToken)
    {
        var saved = await preferences.UpdateAsync(this.GetUserId(), update, cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(saved));
    }

    private Guid GetUserId() => currentUser.UserId
        ?? throw new BusinessException(ErrorCodes.Unauthenticated, "登录态已失效，请重新登录");
}

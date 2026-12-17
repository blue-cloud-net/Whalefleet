using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

using Whalefleet.Api.Security;
using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Auditing;
using Whalefleet.Application.Common;
using Whalefleet.Application.Files;
using Whalefleet.Application.Platform;
using Whalefleet.Core.Auditing;

namespace Whalefleet.Api.Controllers;

/// <summary>
/// 管理站点名称、默认导航和上传设置。
/// </summary>
[ApiController]
[Authorize]
public sealed class SiteSettingsController(
    ISiteSettingsStore store, IOptions<FilesOptions> files, IAuditLogger audit) : ControllerBase
{
    /// <summary>
    /// 登录页使用的公开站点名称。
    /// </summary>
    [AllowAnonymous]
    [HttpGet("/api/v1/site/info")]
    public async Task<IActionResult> GetInfoAsync(CancellationToken cancellationToken)
    {
        var settings = await store.GetAsync(cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(new { settings.SiteName }));
    }

    /// <summary>
    /// 当前用户使用的默认导航和有效上传上限。
    /// </summary>
    [HttpPost("/api/v1/site/get")]
    public async Task<IActionResult> GetAsync(CancellationToken cancellationToken)
    {
        var settings = await store.GetAsync(cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(new
        {
            settings.SiteName,
            settings.LandingPage,
            settings.LandingHost,
            MaxUploadBytes = Math.Min(settings.MaxUploadBytes ?? Int64.MaxValue, files.Value.MaxUploadBytes),
        }));
    }

    /// <summary>
    /// 读取管理员可编辑的站点设置。
    /// </summary>
    [HttpPost("/api/v1/admin/settings/site/get")]
    [Authorize(Policy = PermissionPolicies.SiteSettingsWrite)]
    public async Task<IActionResult> GetAdminAsync(CancellationToken cancellationToken)
    {
        var settings = await store.GetAsync(cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(new { settings, DeploymentUploadLimit = files.Value.MaxUploadBytes }));
    }

    /// <summary>
    /// 按版本保存站点设置。
    /// </summary>
    [HttpPost("/api/v1/admin/settings/site/update")]
    [Authorize(Policy = PermissionPolicies.SiteSettingsWrite)]
    public async Task<IActionResult> UpdateAsync(SiteSettings request, CancellationToken cancellationToken)
    {
        var saved = await store.TryUpdateAsync(request.Normalize(files.Value.MaxUploadBytes), cancellationToken)
            .ConfigureAwait(false);
        if (saved is null)
        {
            return this.Conflict(ApiResults.Fail<object>(ErrorCodes.ValidationFailed, "站点设置已被其他管理员更新"));
        }

        await audit.RecordAsync(new AuditLogDraft
        {
            Category = AuditCategory.Activity,
            Action = "platform.settings.update",
            Outcome = AuditOutcome.Success,
        }, cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(saved));
    }
}

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

using Whalefleet.Agent.Transport;
using Whalefleet.Application.Abstractions.Metrics;
using Whalefleet.Infrastructure.Agents;

namespace Whalefleet.Api.Agents;

/// <summary>
/// 边缘 Agent 的注册与签到端点。
/// </summary>
[ApiController]
[Route("api/v1/agent")]
public sealed class EdgeAgentEndpoints(
    AgentConnectionStore store,
    AgentSessions sessions,
    TimeProvider time) : ControllerBase
{
    /// <summary>
    /// 校验注册码并完成一次注册。
    /// </summary>
    /// <param name="enrollment">注册载荷。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>注册成功返回 204，失败返回 400 或 401。</returns>
    [AllowAnonymous]
    [HttpPost("enroll")]
    [RequestSizeLimit(4096)]
    public async Task<IActionResult> EnrollAsync(AgentEnrollment enrollment, CancellationToken cancellationToken)
    {
        if (!this.Request.IsHttps || !IsValid(enrollment.Identity)
            || !IsSecret(enrollment.Code) || !IsSecret(enrollment.Credential))
        {
            return this.BadRequest();
        }

        return await store.EnrollAsync(enrollment.Code, enrollment.Identity.InstallationId,
            enrollment.Credential, time.GetUtcNow(), cancellationToken).ConfigureAwait(false)
            ? this.NoContent()
            : this.Unauthorized();
    }

    /// <summary>
    /// Agent 签到：刷新存活状态并回应唤醒请求。
    /// </summary>
    /// <param name="identity">Agent 上报的身份信息。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>签到应答；凭据无效返回 401。</returns>
    [Authorize(AuthenticationSchemes = AgentAuthentication.SchemeName)]
    [HttpPost("check-in")]
    [RequestSizeLimit(4096)]
    public async Task<IActionResult> CheckInAsync(AgentIdentity identity, CancellationToken cancellationToken)
    {
        if (!IsValid(identity) || this.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            != identity.InstallationId.ToString("N"))
        {
            return this.BadRequest();
        }

        var binding = await store
            .FindInstallationAsync(identity.InstallationId, cancellationToken)
            .ConfigureAwait(false);
        return binding is { Enabled: 1, CredentialHash: not null }
            ? this.Ok(sessions.CheckIn(binding, identity))
            : this.Unauthorized();
    }

    private static bool IsValid(AgentIdentity identity) =>
        identity is { InstallationId: var id, Version.Length: > 0 and <= 64 } && id != Guid.Empty;

    private static bool IsSecret(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

[Authorize(AuthenticationSchemes = AgentAuthentication.SchemeName)]
internal sealed class EdgeAgentHub(
    AgentConnectionStore store, AgentSessions sessions, HostMetricsStore metrics) : Hub
{
    private const string _hostKey = "AgentHostId";
    private const string _hostNameKey = "AgentHostName";

    [HubMethodName("Register")]
    public async Task RegisterAsync(Guid ticket, Guid sessionId)
    {
        if (!Guid.TryParseExact(this.Context.UserIdentifier, "N", out var installationId)
            || this.Context.Items.ContainsKey(_hostKey))
        {
            throw new HubException("Agent 会话注册无效");
        }

        var binding = await store
            .FindInstallationAsync(installationId, this.Context.ConnectionAborted)
            .ConfigureAwait(false);
        var caller = this.Clients.Caller;
        if (binding is not { Enabled: 1, CredentialHash: not null }
            || !sessions.Register(binding, ticket, sessionId, this.Context.ConnectionId, null,
                (frame, token) => caller.SendAsync(AgentProtocol.FrameMethod, frame, token), this.Context.Abort))
        {
            throw new HubException("Agent 建链票据无效或已过期");
        }

        this.Context.Items[_hostKey] = binding.Id;
        this.Context.Items[_hostNameKey] = binding.HostName;
    }

    public void Frame(TunnelFrame frame)
    {
        if (this.Context.Items.TryGetValue(_hostKey, out var value) && value is Guid id)
        {
            sessions.Receive(id, this.Context.ConnectionId, frame);
        }
    }

    public void Heartbeat()
    {
        if (this.Context.Items.TryGetValue(_hostKey, out var value) && value is Guid id)
        {
            sessions.Heartbeat(id, this.Context.ConnectionId);
        }
    }

    /// <summary>
    /// 接收 Agent 主动上报的宿主机指标。
    /// </summary>
    /// <param name="sample">采样。</param>
    /// <remarks>
    /// <para><b>边缘模式下指标由 Agent 推</b>（与直连模式的「平台拉」相对）。</para>
    /// <para><b>主机名取自注册时的绑定</b>，不采信载荷里的主机名——
    /// 载荷里的主机名是 Agent 自己写的，写错了就会把指标挂到不存在的机器上。</para>
    /// </remarks>
    [HubMethodName("ReportHostMetrics")]
    public void ReportHostMetrics(HostMetricsSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);

        if (this.Context.Items.TryGetValue(_hostKey, out var value) && value is Guid id
            && this.Context.Items.TryGetValue(_hostNameKey, out var name) && name is string hostName)
        {
            metrics.Record(hostName, sample, HostMetricSources.AgentEdge);
        }
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        if (this.Context.Items.TryGetValue(_hostKey, out var value) && value is Guid id)
        {
            sessions.Disconnected(id, this.Context.ConnectionId);
        }

        return base.OnDisconnectedAsync(exception);
    }
}

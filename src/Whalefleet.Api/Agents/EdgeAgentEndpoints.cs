using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

using Whalefleet.Agent.Transport;
using Whalefleet.Infrastructure.Agents;

namespace Whalefleet.Api.Agents;

[ApiController]
[Route("api/v1/agent")]
public sealed class EdgeAgentEndpoints(AgentConnectionStore store, AgentSessions sessions, TimeProvider time) : ControllerBase
{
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

        var binding = await store.FindInstallationAsync(identity.InstallationId, cancellationToken).ConfigureAwait(false);
        return binding is { Enabled: 1, CredentialHash: not null }
            ? this.Ok(sessions.CheckIn(binding, identity))
            : this.Unauthorized();
    }

    private static bool IsValid(AgentIdentity identity) =>
        identity is { InstallationId: var id, Version.Length: > 0 and <= 64 } && id != Guid.Empty;

    private static bool IsSecret(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

[Authorize(AuthenticationSchemes = AgentAuthentication.SchemeName)]
internal sealed class EdgeAgentHub(AgentConnectionStore store, AgentSessions sessions) : Hub
{
    private const string _hostKey = "AgentHostId";

    [HubMethodName("Register")]
    public async Task RegisterAsync(Guid ticket, Guid sessionId)
    {
        if (!Guid.TryParseExact(this.Context.UserIdentifier, "N", out var installationId)
            || this.Context.Items.ContainsKey(_hostKey))
        {
            throw new HubException("Agent 会话注册无效");
        }

        var binding = await store.FindInstallationAsync(installationId, this.Context.ConnectionAborted).ConfigureAwait(false);
        var caller = this.Clients.Caller;
        if (binding is not { Enabled: 1, CredentialHash: not null }
            || !sessions.Register(binding, ticket, sessionId, this.Context.ConnectionId, null,
                (frame, token) => caller.SendAsync(AgentProtocol.FrameMethod, frame, token), this.Context.Abort))
        {
            throw new HubException("Agent 建链票据无效或已过期");
        }

        this.Context.Items[_hostKey] = binding.Id;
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

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        if (this.Context.Items.TryGetValue(_hostKey, out var value) && value is Guid id)
        {
            sessions.Disconnected(id, this.Context.ConnectionId);
        }

        return base.OnDisconnectedAsync(exception);
    }
}

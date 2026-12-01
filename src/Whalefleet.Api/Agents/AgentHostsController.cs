using System.Security.Cryptography;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Whalefleet.Api.Errors;
using Whalefleet.Api.Security;
using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Agents;
using Whalefleet.Application.Common;
using Whalefleet.Core.Hosts;
using Whalefleet.Infrastructure.Agents;

namespace Whalefleet.Api.Agents;

[ApiController]
[GlobalHostManagement]
[Authorize(Policy = PermissionPolicies.HostsManage)]
[Route("api/v1/admin/hosts")]
public sealed class AgentHostsController(
    IHostRepository hosts, IDockerHostAccessor accessor, AgentConnectionStore store, AgentSessions sessions,
    HostOperations operations, ICurrentUser actor, TimeProvider time) : ControllerBase
{
    [HttpPost("agent/create")]
    public async Task<IActionResult> CreateAsync(AgentHostCreate request, CancellationToken cancellationToken)
    {
        var configuration = Validate(request.Connection);
        if (await hosts.ExistsByNameAsync(request.Name.Trim(), cancellationToken).ConfigureAwait(false))
        {
            throw new BusinessException(ErrorCodes.HostNameAlreadyExists, "主机名已被占用");
        }

        var host = DockerHost.Register(Guid.NewGuid(), request.Name, DockerHostType.Agent,
            new HostEndpoint(configuration.Endpoint ?? "agent:edge"), HostCredentials.None);
        await store.CreateHostAsync(host, configuration.Mode, configuration.Endpoint, configuration.AuthorityPem,
            configuration.Credential, actor.UserId ?? Guid.Empty, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await this.RefreshAsync(host.Id, cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(new { host.Name }));
    }

    [HttpPost("{hostId}/agent/configure")]
    public async Task<IActionResult> ConfigureAsync(
        string hostId, AgentHostConfiguration request, CancellationToken cancellationToken)
    {
        var host = await accessor.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        using var operation = operations.Begin(host.Id);
        var configuration = Validate(request);
        if (configuration.Mode != "direct" || host.Type != DockerHostType.Agent
            || !await store.ConfigureDirectAsync(host.Id, configuration.Endpoint!, configuration.AuthorityPem,
                configuration.Credential!, cancellationToken).ConfigureAwait(false))
        {
            throw BusinessException.Validation("直连配置不可修改，请先完成撤销或确认连接模式");
        }

        await this.RefreshAsync(host.Id, cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(sessions.GetStatus(host)));
    }

    [HttpPost("{hostId}/agent/pairing/create")]
    public async Task<IActionResult> IssueCodeAsync(string hostId, CancellationToken cancellationToken)
    {
        var host = await accessor.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        using var operation = operations.Begin(host.Id);
        var now = time.GetUtcNow();
        var code = await store.IssueCodeAsync(host.Id, now, cancellationToken).ConfigureAwait(false)
            ?? throw BusinessException.Validation("当前主机没有待配对的 Edge 配置");
        this.Response.Headers.CacheControl = "no-store";
        return this.Ok(ApiResults.Ok(new { Code = code, ExpiresAt = now.AddMinutes(10) }));
    }

    [HttpPost("{hostId}/agent/pairing/revoke")]
    public async Task<IActionResult> RevokeAsync(string hostId, CancellationToken cancellationToken)
    {
        var host = await accessor.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        using var operation = operations.Begin(host.Id);
        await store.RevokeAsync(host.Id, cancellationToken).ConfigureAwait(false);
        await this.RefreshAsync(host.Id, cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(sessions.GetStatus(host)));
    }

    [HttpPost("{hostId}/agent/migration/prepare")]
    public async Task<IActionResult> PrepareAsync(
        string hostId, AgentHostConfiguration request, CancellationToken cancellationToken)
    {
        var host = await accessor.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        using var operation = operations.Begin(host.Id);
        host = await accessor.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        if (host.Type == DockerHostType.Agent || !host.Enabled)
        {
            throw BusinessException.Validation("仅已启用的 Socket 或 TCP 主机可以切换到 Agent");
        }

        var configuration = Validate(request);
        if (await store.FindAsync(host.Id, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw BusinessException.Validation("已有候选连接，请先取消");
        }

        await store.CreateAsync(host.Id, configuration.Mode, configuration.Endpoint, configuration.AuthorityPem,
            configuration.Credential, cancellationToken).ConfigureAwait(false);
        await this.RefreshAsync(host.Id, cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(sessions.GetStatus(host)));
    }

    [HttpPost("{hostId}/agent/migration/status")]
    public async Task<IActionResult> StatusAsync(string hostId, CancellationToken cancellationToken)
    {
        var host = await accessor.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        await this.RefreshAsync(host.Id, cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(sessions.GetStatus(host)));
    }

    [HttpPost("{hostId}/agent/migration/cancel")]
    public async Task<IActionResult> CancelAsync(string hostId, CancellationToken cancellationToken)
    {
        var host = await accessor.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        using var operation = operations.Begin(host.Id);
        host = await accessor.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        if (host.Type == DockerHostType.Agent)
        {
            throw BusinessException.Validation("连接切换已经完成");
        }

        await store.RemoveCandidateAsync(host.Id, cancellationToken).ConfigureAwait(false);
        sessions.Remove(host.Id);
        return this.Ok(ApiResults.Ok());
    }

    [HttpPost("{hostId}/agent/migration/confirm")]
    public async Task<IActionResult> ConfirmAsync(string hostId, CancellationToken cancellationToken)
    {
        var host = await accessor.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        using var lease = await operations.QuiesceAsync(host.Id, cancellationToken).ConfigureAwait(false);
        host = await accessor.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        if (host.Type == DockerHostType.Agent)
        {
            return this.Ok(ApiResults.Ok(sessions.GetStatus(host)));
        }

        var binding = await store.FindAsync(host.Id, cancellationToken).ConfigureAwait(false)
            ?? throw BusinessException.Validation("缺少可确认的 Agent 候选连接");
        using var agentLease = sessions.Retain(host.Id);
        string? oldEngineId;
        var fingerprint = AgentEngineIdentity.Fingerprint(host);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var oldClient = await accessor.GetClientAsync(host.Name, timeout.Token).ConfigureAwait(false);
            oldEngineId = (await oldClient.System.GetSystemInfoAsync(timeout.Token).ConfigureAwait(false)).ID;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or IOException or OperationCanceledException or BusinessException)
        {
            oldEngineId = await store.ReadEngineAsync(host.Id, fingerprint, cancellationToken).ConfigureAwait(false);
        }

        var candidate = await sessions.ConnectAsync(host.Id, cancellationToken).ConfigureAwait(false);
        var newEngineId = (await candidate.System.GetSystemInfoAsync(cancellationToken).ConfigureAwait(false)).ID;
        if (String.IsNullOrWhiteSpace(oldEngineId) || !String.Equals(oldEngineId, newEngineId, StringComparison.Ordinal))
        {
            throw BusinessException.Validation("无法确认新旧连接指向同一个 Docker Engine");
        }

        if (!await store.PromoteAsync(host, binding.Revision, actor.UserId ?? Guid.Empty, time.GetUtcNow(), cancellationToken)
                .ConfigureAwait(false))
        {
            throw BusinessException.Validation("主机配置已变更，请重新验证");
        }

        accessor.Invalidate(DockerHostConnection.From(host));
        await this.RefreshAsync(host.Id, cancellationToken).ConfigureAwait(false);
        var updated = await accessor.ResolveAsync(hostId, cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok(sessions.GetStatus(updated)));
    }

    private async Task RefreshAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } binding)
        {
            sessions.Observe(binding);
        }
    }

    private static AgentHostConfiguration Validate(AgentHostConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.Mode == "edge")
        {
            return new("edge", null, null, null);
        }

        if (configuration.Mode != "direct" || !Uri.TryCreate(configuration.Endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !String.IsNullOrEmpty(uri.UserInfo)
            || uri.AbsolutePath != "/" || !String.IsNullOrEmpty(uri.Query) || !String.IsNullOrEmpty(uri.Fragment)
            || configuration.Credential is not { Length: 64 } secret || !secret.All(Uri.IsHexDigit)
            || configuration.AuthorityPem is { Length: > 8192 })
        {
            throw BusinessException.Validation("直连需要 HTTPS 地址及 64 位十六进制安装凭据");
        }

        var pem = String.IsNullOrWhiteSpace(configuration.AuthorityPem) ? null : configuration.AuthorityPem;
        try
        {
            using var tls = new AgentTls(pem);
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            throw BusinessException.Validation("Agent CA PEM 无效");
        }

        return new("direct", uri.AbsoluteUri, pem, secret);
    }
}

public sealed record AgentHostCreate(string Name, AgentHostConfiguration Connection);

public sealed record AgentHostConfiguration(string Mode, string? Endpoint, string? AuthorityPem, string? Credential);

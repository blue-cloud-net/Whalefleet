using System.Security.Claims;
using System.Text.Encodings.Web;

using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

using Whalefleet.Infrastructure.Agents;

namespace Whalefleet.Api.Agents;

internal sealed class AgentAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    AgentConnectionStore store) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "WhalefleetAgent";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = this.Request.Headers.Authorization.ToString();
        if (!this.Request.IsHttps || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            || header.Length != 104 || header[39] != '.'
            || !Guid.TryParseExact(header.AsSpan(7, 32), "N", out var installationId))
        {
            return AuthenticateResult.NoResult();
        }

        var binding = await store
            .FindInstallationAsync(installationId, this.Context.RequestAborted)
            .ConfigureAwait(false);
        if (binding is not { Mode: "edge", Enabled: 1, CredentialHash: { } hash }
            || !AgentConnectionStore.Matches(header[40..], hash))
        {
            return AuthenticateResult.Fail("Agent 凭据不可用");
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, installationId.ToString("N"))], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}

using System.Security.Cryptography;
using System.Text;

using Whalefleet.Application.Abstractions;
using Whalefleet.Core.Hosts;

namespace Whalefleet.Infrastructure.Agents;

public static class AgentEngineIdentity
{
    public static string Fingerprint(DockerHost host)
    {
        var configuration = DockerHostConnection.From(host);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{configuration.Type}\n{configuration.Endpoint}\n{configuration.Auth.CacheDiscriminator}")));
    }
}

using System.Security.Cryptography;
using System.Text;

using Whalefleet.Application.Abstractions;
using Whalefleet.Core.Hosts;

namespace Whalefleet.Infrastructure.Agents;

/// <summary>
/// Agent 连接指纹的计算。
/// </summary>
public static class AgentEngineIdentity
{
    /// <summary>
    /// 计算主机当前连接的指纹：端点与认证方式变了指纹就会变。
    /// </summary>
    /// <param name="host">主机。</param>
    /// <returns>十六进制小写的指纹。</returns>
    public static string Fingerprint(DockerHost host)
    {
        var configuration = DockerHostConnection.From(host);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{configuration.Type}\n{configuration.Endpoint}\n{configuration.Auth.CacheDiscriminator}")));
    }
}

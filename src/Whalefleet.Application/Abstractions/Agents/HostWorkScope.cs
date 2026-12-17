using Microsoft.Extensions.DependencyInjection;

using Whalefleet.Core.Hosts;

namespace Whalefleet.Application.Abstractions.Agents;

/// <summary>
/// 把非 HTTP 操作计入主机切换与 Edge 会话的生命周期。
/// </summary>
public sealed class HostWorkScope(IDisposable? operation, IDisposable? agentLease) : IDisposable
{
    /// <summary>
    /// 解析主机并把这次非 HTTP 操作计入主机切换与 Edge 会话的生命周期。
    /// </summary>
    /// <param name="services">用于解析依赖的服务提供器。</param>
    /// <param name="hostName">主机名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>作用域句柄；未登记主机操作协调器时返回 <see langword="null"/>。</returns>
    public static async Task<HostWorkScope?> BeginAsync(
        IServiceProvider services, string hostName, CancellationToken cancellationToken)
    {
        var operations = services.GetService<HostOperations>();
        if (operations is null)
        {
            return null;
        }

        var accessor = services.GetRequiredService<IDockerHostAccessor>();
        var host = await accessor.ResolveAsync(hostName, cancellationToken).ConfigureAwait(false);
        var operation = operations.Begin(host.Id);
        var agentLease = host.Type == DockerHostType.Agent
            ? services.GetService<IAgentHostAccess>()?.Retain(host.Id)
            : null;
        return new HostWorkScope(operation, agentLease);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        agentLease?.Dispose();
        operation?.Dispose();
    }
}

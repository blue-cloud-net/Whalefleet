using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Whalefleet.Application.Containers;

namespace Whalefleet.Api.DependencyInjection;

/// <summary>
/// Api 层的容器占用聚合注册扩展。
/// </summary>
/// <remarks>
/// <para><b>为什么绑定放在 Api 层</b>：配置绑定是<b>入站适配器</b>的职责。
/// 选项的<b>形状</b>（<see cref="UsageOptions"/>）定义在应用层，因为聚合器与清理任务都要读它；
/// 而「从配置源的哪一节读、怎么校验」是入站侧的事。</para>
/// <para><b>为什么必须 <c>ValidateOnStart</c></b>：把每主机采样上限配成 0 之类的非法值，
/// 必须在启动时炸，而不是表现为「页面永远是空的」。</para>
/// </remarks>
public static class UsageServiceCollectionExtensions
{
    /// <summary>
    /// 注册容器占用聚合（0.19.0 容器使用状态页）相关服务。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="configuration">配置根（读取 <c>Usage</c> 节）。</param>
    /// <returns>同一 <see cref="IServiceCollection"/> 实例，便于链式调用。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public static IServiceCollection AddApiUsage(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services
            .AddOptions<UsageOptions>()
            .Bind(configuration.GetSection(UsageOptions.SectionName))
            .Validate(
                static options => options.IsValid(),
                "Usage 配置非法：每主机采样上限 / 单次历史容器上限 / 主机空闲释放分钟数 / 清理扫描间隔 必须为正值")
            .ValidateOnStart();

        return services;
    }
}

using Microsoft.Extensions.Configuration;

using Whalefleet.Api.Metrics;
using Whalefleet.Application.Abstractions.Metrics;

namespace Whalefleet.Api.Configuration;

/// <summary>
/// 各配置节的读取入口。
/// </summary>
/// <remarks>
/// 刻意<b>不在</b> DI 注册期读配置：那些时刻配置源尚未完全构建，
/// 读到的会是空值（本仓库在 CORS 策略上已真实踩过这个坑——
/// 注册期读不到值，于是静默不注册任何策略）。
/// 因此这里由 <c>Program.cs</c> 在建好应用之后显式调用。
/// </remarks>
internal static class ConfigurationReader
{
    /// <summary>
    /// 读取 <c>Spa</c> 配置节。
    /// </summary>
    /// <param name="configuration">配置根。</param>
    /// <returns>SPA 配置；未配置时返回带安全默认值的实例。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configuration"/> 为 <see langword="null"/>。</exception>
    public static SpaOptions ReadSpa(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new SpaOptions();
        configuration.GetSection(SpaOptions.SectionName).Bind(options);
        return options;
    }

    /// <summary>
    /// 读取 <c>Metrics</c> 配置节。
    /// </summary>
    /// <param name="configuration">配置根。</param>
    /// <returns>指标端点选项；未配置时返回带安全默认值的实例（默认关闭）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configuration"/> 为 <see langword="null"/>。</exception>
    public static MetricsOptions ReadMetrics(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new MetricsOptions();
        configuration.GetSection(MetricsOptions.SectionName).Bind(options);
        return options;
    }

    /// <summary>
    /// 读取 <c>LocalHostMetrics</c> 配置节。
    /// </summary>
    /// <param name="configuration">配置根。</param>
    /// <returns>本地采集选项；未配置时返回带安全默认值的实例（默认关闭）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configuration"/> 为 <see langword="null"/>。</exception>
    public static LocalHostMetricsOptions ReadLocalHostMetrics(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new LocalHostMetricsOptions();
        configuration.GetSection(LocalHostMetricsOptions.SectionName).Bind(options);
        return options;
    }
}

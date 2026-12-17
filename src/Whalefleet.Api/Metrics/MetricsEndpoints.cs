using System.Security.Cryptography;
using System.Text;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

using Whalefleet.Application.Abstractions.Metrics;
using Whalefleet.Infrastructure.Metrics;

namespace Whalefleet.Api.Metrics;

/// <summary>
/// Prometheus 采集端点（<c>GET /metrics</c>）。
/// </summary>
/// <remarks>
/// <para><b>为什么不建 Controller</b>：本端点<b>不参与</b> <c>ApiResult</c> 契约——
/// 采集端要的是 Prometheus 文本格式，套上 JSON 信封会让采集端直接解析失败。</para>
/// <para><b>鉴权失败返回 401 而不是 403</b>：令牌不对是「没给出正确身份」，
/// 与「身份正确但权限不足」是两回事。</para>
/// </remarks>
public static class MetricsEndpoints
{
    private const string _bearerPrefix = "Bearer ";

    /// <summary>
    /// 注册 <c>GET /metrics</c> 端点。
    /// </summary>
    /// <param name="endpoints">端点路由构建器。</param>
    /// <param name="options">指标端点选项（令牌在此）。</param>
    /// <param name="registry">指标仓储。</param>
    /// <returns>同一 <paramref name="endpoints"/> 实例，便于链式调用。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public static IEndpointRouteBuilder MapMetrics(
        this IEndpointRouteBuilder endpoints,
        MetricsOptions options,
        IMetricsRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registry);

        endpoints.MapGet("/metrics", async (HttpContext context) =>
        {
            if (!TokenMatches(options.Token, ReadBearerToken(context.Request)))
            {
                // 写了 body 与 Content-Type ⇒ 响应已开始 ⇒ 不会被 UseStatusCodePages 包成 JSON。
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync("unauthorized").ConfigureAwait(false);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/plain; version=0.0.4; charset=utf-8";
            await context.Response
                .WriteAsync(PrometheusTextFormatter.Format(registry.Snapshot()))
                .ConfigureAwait(false);
        });

        return endpoints;
    }

    private static string? ReadBearerToken(HttpRequest request)
    {
        string header = request.Headers.Authorization.ToString();

        if (String.IsNullOrEmpty(header))
        {
            return null;
        }

        if (!header.StartsWith(_bearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return header[_bearerPrefix.Length..].Trim();
    }

    private static bool TokenMatches(string expected, string? presented)
    {
        if (presented is null || expected.Length == 0)
        {
            return false;
        }

        byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
        byte[] presentedBytes = Encoding.UTF8.GetBytes(presented);

        return expectedBytes.Length == presentedBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, presentedBytes);
    }
}

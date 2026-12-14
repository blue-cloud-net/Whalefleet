namespace Whalefleet.Api.Security;

/// <summary>
/// 解析调用方 IP，用于登录失败计数与日志。
/// </summary>
/// <remarks>
/// <para><b>取值来源是 TCP 连接</b>（<c>Connection.RemoteIpAddress</c>），<b>不直接</b>读取
/// <c>X-Forwarded-For</c>：该头可被客户端任意伪造，在没有「可信代理白名单」的前提下采信它，
/// 等于把限流键交给攻击者——伪造一个新 IP 就能无限重试。</para>
/// <para><b>反代场景（0.0.15 起）</b>：部署在 HTTPS 反代之后时，
/// <c>RemoteIpAddress</c> 原本会是<b>反代自己的 IP</b>，于是所有用户的失败计数落进同一个桶——
/// 5 次失败后全体用户在 1 分钟窗口内都无法登录。现由
/// <see cref="Configuration.ForwardedHeadersExtensions.UseConfiguredForwardedHeaders"/>
/// 在管道最前按 <c>ReverseProxy</c> 白名单修正该值；<b>未配置白名单时本类看到的仍是真实 TCP 对端</b>。
/// 因此这里无需也不该自行解析该请求头。</para>
/// <para>无法取得地址时返回 <see cref="Unknown"/> 而不是 <see langword="null"/>：
/// 限流器需要一个稳定的键，<c>null</c> 会让每次调用落到不同的键上而使限流失效。</para>
/// </remarks>
internal static class ClientIpResolver
{
    /// <summary>
    /// 无法解析出 IP 时使用的占位值。
    /// </summary>
    public const string Unknown = "unknown";

    /// <summary>
    /// 解析调用方 IP。
    /// </summary>
    /// <param name="httpContext">当前 HTTP 上下文。</param>
    /// <returns>IP 字符串；无法取得时为 <see cref="Unknown"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="httpContext"/> 为 <see langword="null"/>。</exception>
    public static string Resolve(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var address = httpContext.Connection.RemoteIpAddress;
        if (address is null)
        {
            return Unknown;
        }

        // ⚠️ **IPv4-mapped IPv6 必须归一化成纯 IPv4**：
        // 双栈监听（Docker 的 default bridge 就是 IPv6 socket）下，TCP 对端的 IPv4 地址
        // 会以 `::ffff:a.b.c.d` 的形式出现——那**不是** IPv6 地址，只是 IPv4 的另一种写法。
        // 不归一化的话，审计页与登录限流里会出现 `::ffff:172.18.0.1` 这种读不懂的值，
        // 而同一个地址在别的部署形态下又是 `172.18.0.1`——同一个客户端，两个键。
        // 限流按 IP 分桶，两个键意味着同一客户端占两个桶，限额被悄悄放大一倍。
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return address.ToString();
    }
}

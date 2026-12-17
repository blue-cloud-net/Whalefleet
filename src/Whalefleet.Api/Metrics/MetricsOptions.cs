namespace Whalefleet.Api.Metrics;

/// <summary>
/// 指标端点选项（配置节 <c>Metrics</c>）。
/// </summary>
/// <remarks>
/// <para><b>默认关闭</b>：<c>Enabled=false</c> 时 <c>/metrics</c> 端点<b>根本不注册</b> ⇒ 访问得到 404。
/// 这是刻意的——采集端点会暴露主机名、路由与内部拓扑，默认暴露等于默认泄露。</para>
/// <para><b>令牌是独立于用户 JWT 的静态凭据</b>：采集器不是用户，
/// 让它持有账号权限面（哪怕只读）也不合适。</para>
/// </remarks>
public sealed class MetricsOptions
{
    /// <summary>
    /// 配置节名。
    /// </summary>
    public const string SectionName = "Metrics";

    /// <summary>
    /// 是否启用 <c>GET /metrics</c> 端点。
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// 采集令牌（<c>Authorization: Bearer &lt;令牌&gt;</c>）。
    /// </summary>
    /// <remarks>
    /// 启用而未配置令牌 ⇒ <b>启动即失败</b>（不是「放行匿名」也不是「永远 401」——
    /// 后者会让部署者以为端点已生效而其实一直抓不到数据）。
    /// </remarks>
    public string Token { get; set; } = String.Empty;
}

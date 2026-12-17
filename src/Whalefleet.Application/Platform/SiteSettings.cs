namespace Whalefleet.Application.Platform;

/// <summary>
/// 站点名称、登录导航及资源上传边界。
/// </summary>
public sealed record SiteSettings
{
    /// <summary>
    /// 站点显示名称。
    /// </summary>
    public string SiteName { get; init; } = "Whalefleet";

    /// <summary>
    /// 登录后默认页面。
    /// </summary>
    public string LandingPage { get; init; } = "overview";

    /// <summary>
    /// 主机仪表盘所选主机名。
    /// </summary>
    public string? LandingHost { get; init; }

    /// <summary>
    /// 资源上传限制，空值采用部署设置。
    /// </summary>
    public long? MaxUploadBytes { get; init; }

    /// <summary>
    /// 首次登录后的最长会话时长，0 表示关闭。
    /// </summary>
    public int MaxSessionMinutes { get; init; }

    /// <summary>
    /// 空闲超时，0 表示关闭。
    /// </summary>
    public int IdleSessionMinutes { get; init; }

    /// <summary>
    /// 用于检测并发设置保存。
    /// </summary>
    public long Revision { get; init; }

    /// <summary>
    /// 验证并规范化站点设置。
    /// </summary>
    public SiteSettings Normalize(long deploymentUploadLimit)
    {
        var name = this.SiteName.Trim();
        var host = this.LandingHost?.Trim();
        if (name.Length is < 1 or > 80 || name.Any(Char.IsControl)
            || this.LandingPage is not ("overview" or "hosts" or "host-dashboard")
            || (this.LandingPage == "host-dashboard" && String.IsNullOrWhiteSpace(host))
            || this.MaxUploadBytes is <= 0 || this.MaxUploadBytes > deploymentUploadLimit
            || this.MaxSessionMinutes is < 0 or > 43200
            || this.IdleSessionMinutes is < 0 or > 43200
            || this.Revision < 0)
        {
            throw new ArgumentException("站点设置包含无效的名称、落地页或上传上限。");
        }

        return this with { SiteName = name, LandingHost = this.LandingPage == "host-dashboard" ? host : null };
    }
}

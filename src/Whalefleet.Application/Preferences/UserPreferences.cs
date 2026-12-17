namespace Whalefleet.Application.Preferences;

/// <summary>
/// 跨设备同步的个人偏好。
/// </summary>
public sealed record UserPreferences
{
    /// <summary>
    /// 亮色、暗色或跟随系统。
    /// </summary>
    public string ThemeMode { get; init; } = "system";

    /// <summary>
    /// 主题色。
    /// </summary>
    public string ThemeColor { get; init; } = "blue";

    /// <summary>
    /// 界面语言。
    /// </summary>
    public string Locale { get; init; } = "zh-CN";

    /// <summary>
    /// 每页条数，0 表示全部。
    /// </summary>
    public int PageSize { get; init; } = 20;
}

/// <summary>
/// 仅更新已指定的偏好字段。
/// </summary>
public sealed record UserPreferencesUpdate(
    string? ThemeMode = null,
    string? ThemeColor = null,
    string? Locale = null,
    int? PageSize = null,
    bool InitializeOnly = false)
{
    /// <summary>
    /// 验证偏好值与客户端支持的选项一致。
    /// </summary>
    public void Validate()
    {
        if (this.ThemeMode is not (null or "light" or "dark" or "system")
            || this.ThemeColor is not (null or "blue" or "green" or "purple")
            || this.Locale is not (null or "zh-CN" or "en-US")
            || this.PageSize is not (null or 0 or 10 or 20 or 50 or 100))
        {
            throw new ArgumentException("个人偏好包含不支持的选项。");
        }
    }
}

using Whalefleet.Application.Platform;

namespace Whalefleet.Application.Abstractions;

/// <summary>
/// 站点级设置的持久化。
/// </summary>
public interface ISiteSettingsStore
{
    /// <summary>
    /// 读取当前设置。
    /// </summary>
    Task<SiteSettings> GetAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 检查当前站点会话时限。
    /// </summary>
    Task<bool> HasSessionTimeAsync(Guid sessionId, DateTime utcNow, CancellationToken cancellationToken);

    /// <summary>
    /// 为仍有效的会话记录主动活动。
    /// </summary>
    Task<bool> RecordSessionActivityAsync(Guid sessionId, DateTime utcNow, CancellationToken cancellationToken);

    /// <summary>
    /// 按版本更新设置，版本冲突时返回空。
    /// </summary>
    Task<SiteSettings?> TryUpdateAsync(SiteSettings settings, CancellationToken cancellationToken);
}

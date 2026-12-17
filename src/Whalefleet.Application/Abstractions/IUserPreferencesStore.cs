using Whalefleet.Application.Preferences;

namespace Whalefleet.Application.Abstractions;

/// <summary>
/// 按账号保存个人偏好。
/// </summary>
public interface IUserPreferencesStore
{
    /// <summary>
    /// 读取服务端偏好，尚未创建时返回空。
    /// </summary>
    Task<UserPreferences?> GetAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// 原子初始化或合并偏好。
    /// </summary>
    Task<UserPreferences> UpdateAsync(Guid userId, UserPreferencesUpdate update, CancellationToken cancellationToken);
}

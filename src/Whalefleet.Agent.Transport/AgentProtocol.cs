namespace Whalefleet.Agent.Transport;

/// <summary>
/// Agent 与平台之间的协议常量：连接路径、Hub 方法名与心跳间隔。
/// </summary>
public static class AgentProtocol
{
    /// <summary>
    /// SignalR Hub 的挂载路径。
    /// </summary>
    public const string HubPath = "/hubs/agent";

    /// <summary>
    /// 承载数据帧的 Hub 方法名。
    /// </summary>
    public const string FrameMethod = "Frame";

    /// <summary>
    /// 注册（换取凭据）的 HTTP 路径。
    /// </summary>
    public const string EnrollPath = "/api/v1/agent/enroll";

    /// <summary>
    /// 心跳与状态上报的 HTTP 路径。
    /// </summary>
    public const string CheckInPath = "/api/v1/agent/check-in";

    /// <summary>
    /// 吊销直连凭据的 HTTP 路径。
    /// </summary>
    public const string RevokePath = "/api/v1/agent/direct/revoke";

    /// <summary>
    /// 心跳间隔。
    /// </summary>
    public static TimeSpan Interval { get; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Agent 的身份信息。
/// </summary>
/// <param name="InstallationId">安装标识。</param>
/// <param name="Version">Agent 版本号。</param>
/// <param name="ProtocolVersion">协议版本号。</param>
public sealed record AgentIdentity(Guid InstallationId, string Version, int ProtocolVersion);

/// <summary>
/// 注册成功后下发的凭据。
/// </summary>
/// <param name="Identity">Agent 身份信息。</param>
/// <param name="Code">注册码。</param>
/// <param name="Credential">后续连接使用的凭据。</param>
public sealed record AgentEnrollment(AgentIdentity Identity, string Code, string Credential);

/// <summary>
/// 唤醒消息：平台通知 Agent 有待处理的任务。
/// </summary>
/// <param name="Ticket">任务票据。</param>
/// <param name="SessionId">会话标识。</param>
public sealed record AgentWake(Guid? Ticket, Guid? SessionId);

/// <summary>
/// 握手消息：Agent 与平台确认会话与协议版本。
/// </summary>
/// <param name="SessionId">会话标识。</param>
/// <param name="ProtocolVersion">协议版本号。</param>
public sealed record AgentHandshake(Guid SessionId, int ProtocolVersion);

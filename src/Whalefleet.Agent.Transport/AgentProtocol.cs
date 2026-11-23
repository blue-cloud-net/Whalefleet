namespace Whalefleet.Agent.Transport;

public static class AgentProtocol
{
    public const string HubPath = "/hubs/agent";
    public const string FrameMethod = "Frame";
    public const string EnrollPath = "/api/v1/agent/enroll";
    public const string CheckInPath = "/api/v1/agent/check-in";
    public const string RevokePath = "/api/v1/agent/direct/revoke";
    public static TimeSpan Interval { get; } = TimeSpan.FromSeconds(5);
}

public sealed record AgentIdentity(Guid InstallationId, string Version, int ProtocolVersion);
public sealed record AgentEnrollment(AgentIdentity Identity, string Code, string Credential);
public sealed record AgentWake(Guid? Ticket, Guid? SessionId);
public sealed record AgentHandshake(Guid SessionId, int ProtocolVersion);

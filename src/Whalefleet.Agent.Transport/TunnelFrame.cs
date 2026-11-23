namespace Whalefleet.Agent.Transport;

public enum TunnelFrameKind
{
    Open,
    Opened,
    Data,
    Credit,
    End,
    Reset,
}

public sealed record TunnelFrame(
    Guid SessionId,
    int StreamId,
    TunnelFrameKind Kind,
    int Sequence = 0,
    byte[]? Data = null);

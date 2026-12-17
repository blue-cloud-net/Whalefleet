namespace Whalefleet.Agent.Transport;

/// <summary>
/// 隧道帧类型。
/// </summary>
public enum TunnelFrameKind
{
    /// <summary>
    /// 请求打开一条流。
    /// </summary>
    Open,

    /// <summary>
    /// 流已打开，可以开始传输。
    /// </summary>
    Opened,

    /// <summary>
    /// 数据帧。
    /// </summary>
    Data,

    /// <summary>
    /// 流量控制：授予对端继续发送的额度。
    /// </summary>
    Credit,

    /// <summary>
    /// 写方向结束。
    /// </summary>
    End,

    /// <summary>
    /// 立即中止该流。
    /// </summary>
    Reset,
}

/// <summary>
/// 隧道里的一帧。
/// </summary>
/// <param name="SessionId">会话标识。</param>
/// <param name="StreamId">流标识。</param>
/// <param name="Kind">帧类型。</param>
/// <param name="Sequence">帧序号。</param>
/// <param name="Data">数据负载；非数据帧为 <see langword="null"/>。</param>
public sealed record TunnelFrame(
    Guid SessionId,
    int StreamId,
    TunnelFrameKind Kind,
    int Sequence = 0,
    byte[]? Data = null);

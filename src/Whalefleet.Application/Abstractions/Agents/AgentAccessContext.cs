namespace Whalefleet.Application.Abstractions.Agents;

/// <summary>
/// 后台工作只使用现存的 Agent 会话。
/// </summary>
public static class AgentAccessContext
{
    private static readonly AsyncLocal<bool> _connectedOnly = new();

    /// <summary>
    /// 当前是否只允许使用现存的 Agent 会话。
    /// </summary>
    public static bool ConnectedOnly => _connectedOnly.Value;

    /// <summary>
    /// 在当前作用域内只允许使用现存的 Agent 会话。
    /// </summary>
    /// <returns>用于还原作用域的句柄。</returns>
    public static IDisposable UseConnectedOnly()
    {
        var previous = _connectedOnly.Value;
        _connectedOnly.Value = true;
        return new Restore(previous);
    }

    private sealed class Restore(bool previous) : IDisposable
    {
        public void Dispose() => _connectedOnly.Value = previous;
    }
}

namespace Whalefleet.Application.Abstractions.Agents;

/// <summary>后台工作只使用现存的 Agent 会话。</summary>
public static class AgentAccessContext
{
    private static readonly AsyncLocal<bool> _connectedOnly = new();

    public static bool ConnectedOnly => _connectedOnly.Value;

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

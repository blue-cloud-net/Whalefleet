namespace Whalefleet.Api.Configuration;

internal sealed class BackupDownloadTickets(TimeProvider clock)
{
    private readonly Dictionary<Guid, DownloadGrant> _grants = [];
    private readonly Lock _sync = new();

    public Guid Issue(Guid userId, Guid sessionId)
    {
        var now = clock.GetUtcNow();
        lock (_sync)
        {
            foreach (var key in _grants.Where(item => item.Value.ExpiresAt <= now).Select(item => item.Key).ToArray())
            {
                _grants.Remove(key);
            }

            if (_grants.Count >= 32)
            {
                throw new InvalidOperationException("Too many platform backup downloads are pending.");
            }

            var ticket = Guid.NewGuid();
            _grants.Add(ticket, new DownloadGrant(userId, sessionId, now.AddMinutes(2)));
            return ticket;
        }
    }

    public DownloadGrant? Consume(Guid ticket)
    {
        lock (_sync)
        {
            return _grants.Remove(ticket, out var grant) && grant.ExpiresAt > clock.GetUtcNow() ? grant : null;
        }
    }

    internal sealed record DownloadGrant(Guid UserId, Guid SessionId, DateTimeOffset ExpiresAt);
}

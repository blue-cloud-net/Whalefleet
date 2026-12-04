using Whalefleet.Infrastructure.Persistence;

namespace Whalefleet.Api.Configuration;

internal sealed class BackupDownloadTickets(
    TimeProvider clock,
    IConfiguration configuration,
    PlatformRestoreFiles files,
    IHostApplicationLifetime lifetime,
    ILogger<BackupDownloadTickets> logger)
{
    private readonly Dictionary<Guid, DownloadGrant> _grants = [];
    private readonly Lock _sync = new();
    private static readonly TimeSpan _retention = TimeSpan.FromMinutes(15);

    public void DeleteAbandonedExports()
    {
        if (!Directory.Exists(files.Root))
        {
            return;
        }

        foreach (var work in Directory.EnumerateDirectories(files.Root, "export-*"))
        {
            if (Guid.TryParseExact(Path.GetFileName(work).AsSpan(7), "N", out _))
            {
                this.DeleteWorkDirectory(work);
            }
        }
    }

    public Guid? Issue(Guid userId, Guid sessionId)
    {
        lock (_sync)
        {
            if (_grants.Count >= 4 || _grants.Values.Any(grant => grant.State is "snapshot" or "packaging"))
            {
                return null;
            }

            var ticket = Guid.NewGuid();
            var work = Path.Combine(files.Root, "export-" + ticket.ToString("N"));
            var grant = new DownloadGrant(userId, sessionId, work);
            _grants.Add(ticket, grant);
            _ = Task.Run(() => this.PrepareAsync(ticket, grant), CancellationToken.None);
            return ticket;
        }
    }

    public string? ReadStatus(Guid ticket, Guid userId, Guid sessionId)
    {
        lock (_sync)
        {
            return _grants.TryGetValue(ticket, out var grant) && grant.UserId == userId && grant.SessionId == sessionId
                ? grant.State : null;
        }
    }

    public DownloadGrant? Consume(Guid ticket)
    {
        lock (_sync)
        {
            if (!_grants.TryGetValue(ticket, out var grant) || grant.State != "ready")
            {
                return null;
            }

            _grants.Remove(ticket);
            return grant;
        }
    }

    private async Task PrepareAsync(Guid ticket, DownloadGrant grant)
    {
        var cancellationToken = lifetime.ApplicationStopping;
        try
        {
            PlatformRestoreFiles.CreatePrivateDirectory(grant.Work);
            var database = configuration["Persistence:DatabasePath"]
                ?? throw new InvalidOperationException("Persistence:DatabasePath is required.");
            await using (var output = File.Create(grant.ArchivePath))
            {
                await PlatformBackupArchive.WriteAsync(database, grant.Work, output,
                    !String.IsNullOrWhiteSpace(configuration["Jwt:Secret"]), cancellationToken,
                    () => this.SetState(grant, "packaging")).ConfigureAwait(false);
            }

            File.Delete(Path.Combine(grant.Work, "whalefleet.db"));
            this.SetState(grant, "ready");
        }
        catch (Exception exception)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Platform backup export failed");
            }

            this.Delete(grant);
            this.SetState(grant, "failed");
        }

        try
        {
            await Task.Delay(_retention, clock, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Remove an unclaimed export on graceful shutdown.
        }

        bool expired;
        lock (_sync)
        {
            expired = _grants.Remove(ticket);
        }

        if (expired)
        {
            this.Delete(grant);
        }
    }

    private void SetState(DownloadGrant grant, string state)
    {
        lock (_sync)
        {
            grant.State = state;
        }
    }

    public void Delete(DownloadGrant grant) => this.DeleteWorkDirectory(grant.Work);

    private void DeleteWorkDirectory(string work)
    {
        try
        {
            Directory.Delete(work, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not remove a temporary platform backup");
        }
    }

    internal sealed record DownloadGrant(Guid UserId, Guid SessionId, string Work)
    {
        public string State { get; set; } = "snapshot";

        public string ArchivePath => Path.Combine(this.Work, "backup.zip");
    }
}

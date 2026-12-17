using Dapper;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Persistence;
using Whalefleet.Application.Platform;

namespace Whalefleet.Infrastructure.Persistence;

internal sealed class SqliteSiteSettingsStore(
    IDbConnectionFactory connections,
    TimeProvider timeProvider) : ISiteSettingsStore
{
    private const string _projection = """
        site_name AS SiteName, landing_page AS LandingPage, landing_host AS LandingHost,
        max_upload_bytes AS MaxUploadBytes, max_session_minutes AS MaxSessionMinutes,
        idle_session_minutes AS IdleSessionMinutes, revision AS Revision
        """;

    public async Task<SiteSettings> GetAsync(CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        return await connection.QuerySingleAsync<SiteSettings>(new CommandDefinition(
            $"SELECT {_projection} FROM site_settings WHERE id = 1", cancellationToken: cancellationToken))
            .ConfigureAwait(false);
    }

    internal const string _sessionWithinPolicy = """
        NOT EXISTS (
            SELECT 1 FROM site_settings AS site WHERE site.id = 1 AND (
                (site.max_session_minutes > 0 AND
                 unixepoch(refresh_tokens.creation_time) + site.max_session_minutes * 60 <= unixepoch(@UtcNow))
                OR (site.idle_session_minutes > 0 AND
                    unixepoch(coalesce(refresh_tokens.last_activity_at, refresh_tokens.creation_time))
                        + site.idle_session_minutes * 60 <= unixepoch(@UtcNow))
            )
        )
        """;

    public async Task<bool> HasSessionTimeAsync(Guid sessionId, DateTime utcNow, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        return await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            $"SELECT EXISTS (SELECT 1 FROM refresh_tokens WHERE id = @Id AND revoked_at IS NULL AND expires_at > @UtcNow AND {_sessionWithinPolicy})",
            new { Id = sessionId.ToStorageText(), UtcNow = utcNow }, cancellationToken: cancellationToken))
            .ConfigureAwait(false) == 1;
    }

    public async Task<bool> RecordSessionActivityAsync(
        Guid sessionId,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        return await connection.ExecuteAsync(new CommandDefinition($"""
            UPDATE refresh_tokens SET last_activity_at = @UtcNow
            WHERE id = @Id AND revoked_at IS NULL AND expires_at > @UtcNow AND {_sessionWithinPolicy}
            """, new { Id = sessionId.ToStorageText(), UtcNow = utcNow }, cancellationToken: cancellationToken))
            .ConfigureAwait(false) == 1;
    }

    public async Task<SiteSettings?> TryUpdateAsync(SiteSettings settings, CancellationToken cancellationToken)
    {
        const string sql = $"""
            UPDATE site_settings
            SET site_name = @SiteName, landing_page = @LandingPage, landing_host = @LandingHost,
                max_upload_bytes = @MaxUploadBytes, max_session_minutes = @MaxSessionMinutes,
                idle_session_minutes = @IdleSessionMinutes, revision = revision + 1
            WHERE id = 1 AND revision = @Revision
            RETURNING {_projection}
            """;
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        async Task RevokeExpiredAsync()
        {
            await connection.ExecuteAsync(new CommandDefinition($"""
                UPDATE refresh_tokens SET revoked_at = @UtcNow, previous_token_hash = NULL
                WHERE revoked_at IS NULL AND (expires_at <= @UtcNow OR NOT ({_sessionWithinPolicy}))
                """, new { UtcNow = utcNow }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        await RevokeExpiredAsync().ConfigureAwait(false);
        var previousIdle = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT idle_session_minutes FROM site_settings WHERE id = 1", transaction: transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        var saved = await connection.QuerySingleOrDefaultAsync<SiteSettings>(
            new CommandDefinition(
                sql,
                settings,
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (saved is null)
        {
            return null;
        }

        if (previousIdle == 0 && saved.IdleSessionMinutes > 0)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE refresh_tokens SET last_activity_at = @UtcNow WHERE revoked_at IS NULL AND last_activity_at IS NULL",
                new { UtcNow = utcNow }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        await RevokeExpiredAsync().ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return saved;
    }
}

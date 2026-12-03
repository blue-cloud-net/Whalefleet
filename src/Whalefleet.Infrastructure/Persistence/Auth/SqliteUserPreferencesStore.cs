using Dapper;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Persistence;
using Whalefleet.Application.Preferences;

namespace Whalefleet.Infrastructure.Persistence.Auth;

internal sealed class SqliteUserPreferencesStore(IDbConnectionFactory connections) : IUserPreferencesStore
{
    private const string _select = """
        SELECT theme_mode AS ThemeMode, theme_color AS ThemeColor, locale AS Locale, page_size AS PageSize
        FROM user_preferences WHERE user_id = @UserId
        """;

    public async Task<UserPreferences?> GetAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        return await connection.QuerySingleOrDefaultAsync<UserPreferences>(new CommandDefinition(
            _select, new { UserId = userId.ToStorageText() }, cancellationToken: cancellationToken))
            .ConfigureAwait(false);
    }

    public async Task<UserPreferences> UpdateAsync(
        Guid userId, UserPreferencesUpdate update, CancellationToken cancellationToken)
    {
        update.Validate();
        const string updateSql = """
            INSERT INTO user_preferences (user_id, theme_mode, theme_color, locale, page_size)
            VALUES (@UserId, coalesce(@ThemeMode, 'system'), coalesce(@ThemeColor, 'blue'),
                    coalesce(@Locale, 'zh-CN'), coalesce(@PageSize, 20))
            ON CONFLICT (user_id) DO UPDATE SET
                theme_mode = coalesce(@ThemeMode, user_preferences.theme_mode),
                theme_color = coalesce(@ThemeColor, user_preferences.theme_color),
                locale = coalesce(@Locale, user_preferences.locale),
                page_size = coalesce(@PageSize, user_preferences.page_size)
            WHERE @InitializeOnly = 0;
            """;
        var parameters = new
        {
            UserId = userId.ToStorageText(),
            update.ThemeMode,
            update.ThemeColor,
            update.Locale,
            update.PageSize,
            update.InitializeOnly,
        };

        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            updateSql, parameters, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var saved = await connection.QuerySingleAsync<UserPreferences>(new CommandDefinition(
            _select, parameters, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return saved;
    }
}

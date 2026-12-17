using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using Dapper;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Persistence;
using Whalefleet.Core.Hosts;

namespace Whalefleet.Infrastructure.Agents;

/// <summary>
/// Agent 凭据的持久化及原子配对。
/// </summary>
public sealed class AgentConnectionStore(IDbConnectionFactory connections, ISecretProtector secrets)
{
    private const string _projection = """
        SELECT a.host_id HostId, a.mode Mode, a.endpoint Endpoint, a.authority_pem AuthorityPem,
               a.installation_id InstallationId, a.credential_hash CredentialHash,
               a.protected_credential ProtectedCredential, a.revoke_pending RevokePending, a.revision Revision,
               h.name HostName, h.enabled Enabled, h.type HostType
        FROM host_agents a JOIN hosts h ON h.id = a.host_id
        """;

    /// <summary>
    /// 按主机 <see cref="Guid"/> 读取 Agent 绑定。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>找到时返回绑定，未找到返回 <see langword="null"/>。</returns>
    public Task<AgentBinding?> FindAsync(Guid hostId, CancellationToken cancellationToken) =>
        this.FindAsync("a.host_id = @Id", hostId.ToString("D", CultureInfo.InvariantCulture), cancellationToken);

    /// <summary>
    /// 按安装标识读取 Agent 绑定。
    /// </summary>
    /// <param name="installationId">安装标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>找到时返回绑定，未找到返回 <see langword="null"/>。</returns>
    public Task<AgentBinding?> FindInstallationAsync(Guid installationId, CancellationToken cancellationToken) =>
        this.FindAsync(
            "a.installation_id = @Id",
            installationId.ToString("N", CultureInfo.InvariantCulture),
            cancellationToken);

    /// <summary>
    /// 列出全部 Agent 绑定。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>绑定列表；已删除但待吊销的主机也会保留。</returns>
    public async Task<IReadOnlyList<AgentBinding>> ListAsync(CancellationToken cancellationToken)
    {
        await using var connection = await this.OpenAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<AgentBinding>(new CommandDefinition(
            _projection + " WHERE h.is_deleted = 0 OR a.revoke_pending = 1",
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

    /// <summary>
    /// 为既有主机创建 Agent 绑定。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="mode">接入模式。</param>
    /// <param name="endpoint">Agent 端点。</param>
    /// <param name="authorityPem">CA 证书内容。</param>
    /// <param name="credential">待保护的凭据；为空则不写凭据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task CreateAsync(
        Guid hostId, string mode, string? endpoint, string? authorityPem, string? credential,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO host_agents (host_id, mode, endpoint, authority_pem, protected_credential)
            VALUES (@HostId, @Mode, @Endpoint, @AuthorityPem, @ProtectedCredential)
            """;
        await this.ExecuteAsync(sql, new
        {
            HostId = HostKey(hostId),
            Mode = mode,
            Endpoint = endpoint,
            AuthorityPem = authorityPem,
            ProtectedCredential = credential is null ? null : secrets.Protect(credential),
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 在同一事务里创建主机与其 Agent 绑定：两张表要么都写成功，要么都不写。
    /// </summary>
    /// <param name="host">待创建的主机。</param>
    /// <param name="mode">接入模式。</param>
    /// <param name="endpoint">Agent 端点。</param>
    /// <param name="authorityPem">CA 证书内容。</param>
    /// <param name="credential">待保护的凭据；为空则不写凭据。</param>
    /// <param name="creator">创建者标识。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task CreateHostAsync(
        DockerHost host, string mode, string? endpoint, string? authorityPem, string? credential,
        Guid creator, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = await this.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO hosts (id, name, type, endpoint, auth_kind, creation_time, creator_id,
                               last_modifier_id, deleter_id)
            VALUES (@HostId, @Name, 'agent', @Endpoint, 'none', @Created, @Creator, @EmptyId, @EmptyId)
            """, new
        {
            HostId = HostKey(host.Id), host.Name, Endpoint = host.Endpoint.Value,
            Created = now.UtcDateTime, Creator = HostKey(creator), EmptyId = HostKey(Guid.Empty),
        }, tx, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO host_agents (host_id, mode, endpoint, authority_pem, protected_credential)
            VALUES (@HostId, @Mode, @Endpoint, @AuthorityPem, @ProtectedCredential)
            """, new
        {
            HostId = HostKey(host.Id), Mode = mode, Endpoint = endpoint, AuthorityPem = authorityPem,
            ProtectedCredential = credential is null ? null : secrets.Protect(credential),
        }, tx, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 签发一次性注册码。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="now">当前时刻；注册码自此十分钟内有效。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>注册码明文；该主机已注册或不是边缘模式时返回 <see langword="null"/>。</returns>
    public async Task<string?> IssueCodeAsync(Guid hostId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        const string sql = """
            UPDATE host_agents
            SET enrollment_hash = @EnrollmentHash, enrollment_expires = @Expiry
            WHERE host_id = @HostId AND mode = 'edge' AND installation_id IS NULL
            """;
        var changed = await this.ExecuteAsync(sql, new
        {
            HostId = HostKey(hostId),
            EnrollmentHash = Hash(code),
            Expiry = now.AddMinutes(10).ToUnixTimeSeconds(),
        }, cancellationToken).ConfigureAwait(false);
        return changed == 1 ? code : null;
    }

    /// <summary>
    /// 用注册码完成一次注册。
    /// </summary>
    /// <param name="code">注册码明文。</param>
    /// <param name="installationId">安装标识。</param>
    /// <param name="credential">新生成的凭据明文。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>注册成功返回 <see langword="true"/>。</returns>
    public async Task<bool> EnrollAsync(
        string code, Guid installationId, string credential, DateTimeOffset now, CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE host_agents
            SET installation_id = @InstallationId, credential_hash = @CredentialHash,
                enrollment_hash = NULL, enrollment_expires = NULL, revision = revision + 1
            WHERE enrollment_hash = @EnrollmentHash AND enrollment_expires > @Now AND installation_id IS NULL
              AND mode = 'edge' AND NOT EXISTS (
                  SELECT 1 FROM host_agents occupied WHERE occupied.installation_id = @InstallationId)
              AND EXISTS (SELECT 1 FROM hosts h WHERE h.id = host_id AND h.is_deleted = 0 AND h.enabled = 1)
            """;
        return await this.ExecuteAsync(sql, new
        {
            InstallationId = installationId.ToString("N", CultureInfo.InvariantCulture),
            CredentialHash = Hash(credential),
            EnrollmentHash = Hash(code),
            Now = now.ToUnixTimeSeconds(),
        }, cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <summary>
    /// 配置直连模式的主机端点与凭据。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="endpoint">Agent 端点。</param>
    /// <param name="authorityPem">CA 证书内容。</param>
    /// <param name="credential">待保护的凭据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>配置成功返回 <see langword="true"/>。</returns>
    public async Task<bool> ConfigureDirectAsync(
        Guid hostId, string endpoint, string? authorityPem, string credential, CancellationToken cancellationToken)
    {
        await using var connection = await this.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var changed = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE host_agents
            SET endpoint = @Endpoint, authority_pem = @AuthorityPem, protected_credential = @Credential,
                installation_id = NULL, revision = revision + 1
            WHERE host_id = @HostId AND mode = 'direct' AND revoke_pending = 0 AND protected_credential IS NULL
            """, new { HostId = HostKey(hostId), Endpoint = endpoint, AuthorityPem = authorityPem,
                Credential = secrets.Protect(credential) },
            tx, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (changed != 1)
        {
            return false;
        }

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE hosts SET endpoint = @Endpoint WHERE id = @HostId AND type = 'agent' AND is_deleted = 0
            """, new { HostId = HostKey(hostId), Endpoint = endpoint },
            tx, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// 吊销主机的 Agent 凭据。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public Task RevokeAsync(Guid hostId, CancellationToken cancellationToken) =>
        this.ExecuteAsync("""
            UPDATE host_agents
            SET credential_hash = NULL,
                installation_id = CASE WHEN mode = 'edge' THEN NULL ELSE installation_id END,
                enrollment_hash = NULL, enrollment_expires = NULL, revision = revision + 1,
                revoke_pending = CASE WHEN mode = 'direct' AND protected_credential IS NOT NULL THEN 1 ELSE 0 END
            WHERE host_id = @HostId
            """, new { HostId = HostKey(hostId) }, cancellationToken);

    /// <summary>
    /// 吊销流程收尾：清除待吊销标记与已保护凭据。
    /// </summary>
    /// <param name="binding">当前绑定快照；带版本号做乐观并发校验。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public Task FinishRevocationAsync(AgentBinding binding, CancellationToken cancellationToken) =>
        this.ExecuteAsync("""
            UPDATE host_agents SET revoke_pending = 0, protected_credential = NULL
            WHERE host_id = @HostId AND revision = @Revision AND revoke_pending = 1
            """, new { binding.HostId, binding.Revision }, cancellationToken);

    /// <summary>
    /// 直连模式下认领安装标识。
    /// </summary>
    /// <param name="binding">当前绑定快照。</param>
    /// <param name="installationId">待认领的安装标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>认领成功返回 <see langword="true"/>。</returns>
    public async Task<bool> ClaimDirectAsync(
        AgentBinding binding,
        Guid installationId,
        CancellationToken cancellationToken)
    {
        var id = installationId.ToString("N", CultureInfo.InvariantCulture);
        return await this.ExecuteAsync("""
            UPDATE host_agents SET installation_id = @InstallationId
            WHERE host_id = @HostId AND revision = @Revision AND revoke_pending = 0
              AND (installation_id = @InstallationId OR installation_id IS NULL)
              AND NOT EXISTS (SELECT 1 FROM host_agents other WHERE other.host_id != @HostId
                              AND other.installation_id = @InstallationId)
            """, new { binding.HostId, binding.Revision, InstallationId = id }, cancellationToken)
            .ConfigureAwait(false) == 1;
    }

    /// <summary>
    /// 删除尚未转正为主机的候选绑定。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public Task RemoveCandidateAsync(Guid hostId, CancellationToken cancellationToken) =>
        this.ExecuteAsync("""
            DELETE FROM host_agents WHERE host_id = @HostId
              AND EXISTS (SELECT 1 FROM hosts h WHERE h.id = host_id AND h.type != 'agent')
            """, new { HostId = HostKey(hostId) }, cancellationToken);

    /// <summary>
    /// 把候选主机转正为 Agent 主机。
    /// </summary>
    /// <param name="host">候选主机快照；用于比对类型与端点是否被改动过。</param>
    /// <param name="revision">绑定版本号；不匹配说明配置已被他人改动。</param>
    /// <param name="actor">操作者标识。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>转正成功返回 <see langword="true"/>。</returns>
    public async Task<bool> PromoteAsync(
        DockerHost host, long revision, Guid actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE hosts
            SET type = 'agent',
                endpoint = COALESCE((SELECT endpoint FROM host_agents WHERE host_id = @HostId), 'agent:edge'),
                auth_kind = 'none', auth_config_json = NULL,
                last_modification_time = @Updated, last_modifier_id = @Actor
            WHERE id = @HostId AND type = @OldType AND endpoint = @OldEndpoint
              AND last_modification_time IS @PreviousUpdated
              AND is_deleted = 0 AND enabled = 1 AND EXISTS (
                  SELECT 1 FROM host_agents WHERE host_id = @HostId AND revision = @Revision AND revoke_pending = 0)
            """;
        return await this.ExecuteAsync(sql, new
        {
            HostId = HostKey(host.Id), Revision = revision,
            OldType = host.Type.ToString().ToLowerInvariant(), OldEndpoint = host.Endpoint.Value,
            PreviousUpdated = host.LastModificationTime, Updated = now.UtcDateTime, Actor = HostKey(actor),
        }, cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <summary>
    /// 记住某次连接观察到的 Docker Engine 标识。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="fingerprint">连接指纹。</param>
    /// <param name="engineId">Engine 标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public Task RememberEngineAsync(
        Guid hostId,
        string fingerprint,
        string engineId,
        CancellationToken cancellationToken) =>
        this.ExecuteAsync("""
            INSERT INTO host_engine_observations (host_id, connection_fingerprint, engine_id)
            VALUES (@HostId, @Fingerprint, @EngineId)
            ON CONFLICT(host_id) DO UPDATE SET
              connection_fingerprint = excluded.connection_fingerprint, engine_id = excluded.engine_id
            """, new { HostId = HostKey(hostId), Fingerprint = fingerprint, EngineId = engineId }, cancellationToken);

    /// <summary>
    /// 读取上次观察到的 Docker Engine 标识。
    /// </summary>
    /// <param name="hostId">主机标识。</param>
    /// <param name="fingerprint">连接指纹；指纹变了说明换了目标。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>Engine 标识；没有记录时返回 <see langword="null"/>。</returns>
    public async Task<string?> ReadEngineAsync(Guid hostId, string fingerprint, CancellationToken cancellationToken)
    {
        await using var connection = await this.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT engine_id FROM host_engine_observations
            WHERE host_id = @HostId AND connection_fingerprint = @Fingerprint
            """, new { HostId = HostKey(hostId), Fingerprint = fingerprint }, cancellationToken: cancellationToken))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 解密受保护的凭据。
    /// </summary>
    /// <param name="credential">受保护的凭据文本。</param>
    /// <returns>凭据明文。</returns>
    public string Unprotect(string credential) => secrets.Unprotect(credential);

    /// <summary>
    /// 校验凭据明文与存储的哈希是否一致。
    /// </summary>
    /// <param name="credential">凭据明文。</param>
    /// <param name="hash">十六进制小写的 SHA-256 哈希。</param>
    /// <returns>一致返回 <see langword="true"/>。</returns>
    public static bool Matches(string credential, string hash) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(credential)), Convert.FromHexString(hash));

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string HostKey(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private async Task<AgentBinding?> FindAsync(string condition, string id, CancellationToken cancellationToken)
    {
        await using var connection = await this.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await connection.QuerySingleOrDefaultAsync<AgentBinding>(new CommandDefinition(
            $"{_projection} WHERE h.is_deleted = 0 AND {condition}", new { Id = id },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    private async Task<int> ExecuteAsync(string sql, object parameters, CancellationToken cancellationToken)
    {
        await using var connection = await this.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await connection.ExecuteAsync(
            new CommandDefinition(sql, parameters, cancellationToken: cancellationToken))
            .ConfigureAwait(false);
    }

    private async Task<DbConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = connections.Create();
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

/// <summary>
/// Agent 绑定的数据库投影。
/// </summary>
/// <param name="HostId">主机标识（文本）。</param>
/// <param name="Mode">接入模式。</param>
/// <param name="Endpoint">Agent 端点。</param>
/// <param name="AuthorityPem">CA 证书内容。</param>
/// <param name="InstallationId">安装标识。</param>
/// <param name="CredentialHash">凭据哈希。</param>
/// <param name="ProtectedCredential">受保护的凭据。</param>
/// <param name="RevokePending">待吊销标记。</param>
/// <param name="Revision">绑定版本号，用于乐观并发校验。</param>
/// <param name="HostName">主机名。</param>
/// <param name="Enabled">启用标记。</param>
/// <param name="HostType">主机类型。</param>
public sealed record AgentBinding(
    string HostId, string Mode, string? Endpoint, string? AuthorityPem, string? InstallationId, string? CredentialHash,
    string? ProtectedCredential, long RevokePending, long Revision, string HostName, long Enabled, string HostType)
{
    /// <summary>
    /// 主机标识。
    /// </summary>
    public Guid Id => Guid.Parse(this.HostId);
}

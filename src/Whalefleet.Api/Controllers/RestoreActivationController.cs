using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Whalefleet.Api.Configuration;
using Whalefleet.Api.Security;
using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Auditing;
using Whalefleet.Application.Abstractions.Persistence;
using Whalefleet.Application.Common;
using Whalefleet.Application.Files;
using Whalefleet.Core.Auditing;
using Whalefleet.Core.Permissions;
using Whalefleet.Core.Users;
using Whalefleet.Infrastructure.Persistence;

namespace Whalefleet.Api.Controllers;

/// <summary>恢复后查看和确认实例接管。</summary>
[ApiController]
[Authorize(Policy = PermissionPolicies.PlatformBackup)]
[Route("api/v1/admin/backups")]
public sealed class RestoreActivationController(
    IServiceProvider services,
    ICurrentUser currentUser,
    IUserRepository users,
    IPasswordHasher passwords,
    IConfiguration configuration,
    PlatformRestoreFiles files,
    IDbConnectionFactory connections,
    IHostApplicationLifetime lifetime,
    IAuditLogger audit) : ControllerBase
{
    private static readonly SemaphoreSlim _stageLock = new(1);
    private const long _maxArchiveBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>在线生成并下载平台备份。</summary>
    [HttpPost("export")]
    public Task<IActionResult> ExportAsync(CancellationToken cancellationToken) =>
        this.CreateArchiveResponseAsync(currentUser.UserId, cancellationToken);

    /// <summary>签发绑定当前会话的一次性浏览器下载票据。</summary>
    [HttpPost("export-ticket")]
    public IActionResult IssueExportTicket()
    {
        if (currentUser.UserId is not Guid userId
            || !Guid.TryParse(this.User.FindFirst(JwtClaimNames.SessionId)?.Value, out var sessionId))
        {
            throw new BusinessException(ErrorCodes.Unauthenticated, "登录态已失效，请重新登录");
        }

        try
        {
            this.Response.Headers.CacheControl = "no-store";
            return this.Ok(ApiResults.Ok(new { ticket = services.GetRequiredService<BackupDownloadTickets>().Issue(userId, sessionId) }));
        }
        catch (InvalidOperationException)
        {
            return this.Conflict(ApiResults.Fail<object>(ErrorCodes.ValidationFailed, "备份下载任务已满，请稍后重试"));
        }
    }

    /// <summary>凭一次性票据原生下载备份，先复核当前会话及全局权限。</summary>
    [AllowAnonymous]
    [HttpPost("download")]
    [Consumes("application/x-www-form-urlencoded")]
    public async Task<IActionResult> DownloadAsync(
        [FromForm] Guid ticket,
        [FromServices] ISessionValidator sessions,
        [FromServices] ISiteSettingsStore site,
        [FromServices] IPermissionChecker permissions,
        [FromServices] TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var grant = services.GetRequiredService<BackupDownloadTickets>().Consume(ticket);
        if (grant is null || !await site.HasSessionTimeAsync(grant.SessionId, clock.GetUtcNow().UtcDateTime, cancellationToken)
            .ConfigureAwait(false))
        {
            throw new BusinessException(ErrorCodes.DownloadTicketInvalid, "备份下载凭证已失效");
        }

        var session = await sessions.ValidateAsync(grant.SessionId, null, cancellationToken).ConfigureAwait(false);
        if (session.Outcome != SessionOutcome.Valid || session.UserId != grant.UserId || session.MustChangePassword)
        {
            throw new BusinessException(ErrorCodes.DownloadTicketInvalid, "备份下载凭证已失效");
        }

        await permissions.EnsurePermissionAsync(grant.UserId, null, Permission.PlatformBackup, cancellationToken)
            .ConfigureAwait(false);
        return await this.CreateArchiveResponseAsync(grant.UserId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IActionResult> CreateArchiveResponseAsync(Guid? actorId, CancellationToken cancellationToken)
    {
        var database = configuration["Persistence:DatabasePath"]
            ?? throw new InvalidOperationException("Persistence:DatabasePath is required.");
        var work = Path.Combine(files.Root, "export-" + Guid.NewGuid().ToString("N"));
        PlatformRestoreFiles.CreatePrivateDirectory(work);
        try
        {
            var archivePath = Path.Combine(work, "backup.zip");
            await using (var output = System.IO.File.Create(archivePath))
            {
                await PlatformBackupArchive.WriteAsync(database, work, output,
                    !String.IsNullOrWhiteSpace(configuration["Jwt:Secret"]), cancellationToken).ConfigureAwait(false);
            }

            await this.RecordAsync(AuditActions.PlatformBackupExport, cancellationToken, actorId).ConfigureAwait(false);
            this.Response.Headers.CacheControl = "no-store";
            var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            this.Response.OnCompleted(() =>
            {
                stream.Dispose();
                Directory.Delete(work, recursive: true);
                return Task.CompletedTask;
            });
            return this.File(stream, "application/zip", "whalefleet-backup.zip");
        }
        catch
        {
            Directory.Delete(work, recursive: true);
            throw;
        }
    }

    /// <summary>上传并校验备份，返回短期暂存凭证。</summary>
    [HttpPost("stage")]
    [Consumes("application/octet-stream")]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> StageAsync(CancellationToken cancellationToken)
    {
        if (!configuration.GetValue<bool>("Backup:AutoRestart"))
        {
            return this.Conflict(ApiResults.Fail<object>(ErrorCodes.ValidationFailed, "此部署未启用自动重启"));
        }

        await _stageLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (files.IsQueued || files.IsAwaitingActivation)
            {
                return this.Conflict(ApiResults.Fail<object>(ErrorCodes.ValidationFailed, "已有恢复任务"));
            }

            var work = Path.Combine(files.Root, "upload-" + Guid.NewGuid().ToString("N"));
            var candidate = Path.Combine(work, "candidate");
            PlatformRestoreFiles.CreatePrivateDirectory(candidate);
            try
            {
                var archivePath = Path.Combine(work, "archive.zip");
                await using (var archive = System.IO.File.Create(archivePath))
                {
                    await using var limited = new LimitedReadStream(this.Request.Body, _maxArchiveBytes);
                    await limited.CopyToAsync(archive, cancellationToken).ConfigureAwait(false);
                }

                await using var connection = connections.Create();
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA user_version";
                var version = Convert.ToInt32(
                    await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
                await using var input = System.IO.File.OpenRead(archivePath);
                await PlatformBackupArchive.ValidateAndExtractAsync(input, candidate, _maxArchiveBytes,
                    version, cancellationToken).ConfigureAwait(false);

                await PlatformBackupArchive.EnsureRecoverableAdministratorAsync(candidate, cancellationToken)
                    .ConfigureAwait(false);

                var usesExternalJwtSecret = !String.IsNullOrWhiteSpace(configuration["Jwt:Secret"]);
                if (System.IO.File.Exists(Path.Combine(candidate, "jwt.key")) == usesExternalJwtSecret)
                {
                    throw new InvalidDataException("备份与目标实例的 JWT 密钥来源不匹配");
                }

                var receipt = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                var stage = new StagedRestore(receipt, currentUser.UserId, DateTimeOffset.UtcNow.AddHours(1));
                await System.IO.File.WriteAllTextAsync(Path.Combine(candidate, "receipt.json"),
                    JsonSerializer.Serialize(stage), cancellationToken).ConfigureAwait(false);
                if (Directory.Exists(files.CandidateDirectory))
                {
                    Directory.Delete(files.CandidateDirectory, recursive: true);
                }

                Directory.Move(candidate, files.CandidateDirectory);
                return this.Ok(ApiResults.Ok(new { receipt, stage.ExpiresAt }));
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException or Microsoft.Data.Sqlite.SqliteException)
            {
                throw new BusinessException(ErrorCodes.ValidationFailed, "备份格式无效、已损坏或与目标实例不兼容");
            }
            finally
            {
                Directory.Delete(work, recursive: true);
            }
        }
        finally
        {
            _stageLock.Release();
        }
    }

    /// <summary>确认恢复，提交响应后由进程监管器拉起新实例。</summary>
    [HttpPost("apply")]
    public async Task<IActionResult> ApplyAsync(ApplyRequest request, CancellationToken cancellationToken)
    {
        await this.VerifyPasswordAsync(request.Password, cancellationToken).ConfigureAwait(false);
        await _stageLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stage = await this.ReadStageAsync(cancellationToken).ConfigureAwait(false);
            if (stage is null || stage.UserId != currentUser.UserId || !MatchesReceipt(stage, request.Receipt))
            {
                throw new BusinessException(ErrorCodes.ValidationFailed, "恢复暂存已过期或凭证无效");
            }

            if (!files.IsQueued)
            {
                try
                {
                    files.Queue();
                }
                catch (InvalidOperationException)
                {
                    return this.Conflict(ApiResults.Fail<object>(ErrorCodes.ValidationFailed, "已有恢复任务或保留的回滚集"));
                }
            }

            await this.RecordAsync(AuditActions.PlatformBackupApply, CancellationToken.None).ConfigureAwait(false);
            services.GetRequiredService<RestoreActivationGate>().BeginShutdown();
            this.Response.OnCompleted(() =>
            {
                lifetime.StopApplication();
                return Task.CompletedTask;
            });
            return this.Accepted(ApiResults.Ok(new { state = "restarting" }));
        }
        finally
        {
            _stageLock.Release();
        }
    }

    /// <summary>凭短期恢复回执查询状态，适用于旧会话已经失效的浏览器。</summary>
    [AllowAnonymous]
    [HttpPost("/api/v1/backups/restore-status")]
    public async Task<IActionResult> RestoreStatusAsync(ReceiptRequest request, CancellationToken cancellationToken)
    {
        var stage = await this.ReadStageAsync(cancellationToken).ConfigureAwait(false);
        if (stage is null || !MatchesReceipt(stage, request.Receipt))
        {
            return this.NotFound(ApiResults.Fail<object>(ErrorCodes.ValidationFailed, "恢复回执无效"));
        }

        this.Response.Headers.CacheControl = "no-store";
        var state = (files.IsAwaitingActivation, files.IsQueued, files.WasRolledBack, files.WasActivated) switch
        {
            (true, _, _, _) => "awaitingActivation",
            (_, true, _, _) => "restarting",
            (_, _, true, _) => "rolledBack",
            (_, _, _, true) => "activated",
            _ => "staged",
        };
        return this.Ok(ApiResults.Ok(new { state }));
    }

    private async Task<StagedRestore?> ReadStageAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = System.IO.File.OpenRead(Path.Combine(files.CandidateDirectory, "receipt.json"));
            return await JsonSerializer.DeserializeAsync<StagedRestore>(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static bool MatchesReceipt(StagedRestore stage, string receipt) =>
        stage.ExpiresAt > DateTimeOffset.UtcNow
        && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(stage.Receipt), System.Text.Encoding.UTF8.GetBytes(receipt));

    /// <summary>查看恢复实例是否等待接管。</summary>
    [HttpPost("activation-status")]
    public async Task<IActionResult> GetStatusAsync(CancellationToken cancellationToken)
    {
        var gate = services.GetRequiredService<RestoreActivationGate>();
        var hosts = new List<ActivationHost>();
        var webhookCount = 0;
        var policyCount = 0;
        if (gate.IsPending)
        {
            await using var connection = connections.Create();
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT hosts.name, hosts.type, agents.mode, hosts.enabled
                FROM hosts LEFT JOIN host_agents AS agents ON agents.host_id = hosts.id
                WHERE hosts.is_deleted = 0 ORDER BY hosts.name
                """;
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    hosts.Add(new ActivationHost(reader.GetString(0), reader.GetString(1),
                        reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetBoolean(3)));
                }
            }

            command.CommandText = """
                SELECT (SELECT count(*) FROM container_webhooks WHERE is_deleted = 0 AND webhook_enabled = 1)
                       + (SELECT count(*) FROM composes WHERE is_deleted = 0 AND webhook_enabled = 1)
                """;
            webhookCount = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                CultureInfo.InvariantCulture);
            command.CommandText = "SELECT count(*) FROM image_update_policies WHERE is_deleted = 0 AND is_enabled = 1";
            policyCount = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                CultureInfo.InvariantCulture);
        }

        return this.Ok(ApiResults.Ok(new { gate.IsPending, hosts, webhookCount, policyCount }));
    }

    private sealed record ActivationHost(string Name, string Type, string? AgentMode, bool Enabled);

    /// <summary>验证管理员密码并启用实例外部管理通道。</summary>
    [HttpPost("activate")]
    public async Task<IActionResult> ActivateAsync(ActivateRequest request, CancellationToken cancellationToken)
    {
        await this.VerifyPasswordAsync(request.Password, cancellationToken).ConfigureAwait(false);
        if (!request.SourceStopped)
        {
            throw new BusinessException(ErrorCodes.ValidationFailed, "请确认源实例已停止管理这些主机");
        }

        services.GetRequiredService<RestoreActivationGate>().Activate();
        await this.RecordAsync(AuditActions.PlatformBackupActivate, cancellationToken).ConfigureAwait(false);
        return this.Ok(ApiResults.Ok());
    }

    private async Task VerifyPasswordAsync(string password, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId)
        {
            throw new BusinessException(ErrorCodes.Unauthenticated, "管理员凭据无效");
        }

        var user = await users.QueryByIdAsync(userId, cancellationToken).ConfigureAwait(false);
        if (user is null || !passwords.Verify(password, user.PasswordHash))
        {
            throw new BusinessException(ErrorCodes.Unauthenticated, "管理员凭据无效");
        }

    }

    private Task RecordAsync(string action, CancellationToken cancellationToken, Guid? actorId = null) =>
        audit.RecordAsync(new AuditLogDraft
        {
            Category = AuditCategory.Activity,
            Action = action,
            ActorId = actorId,
            Outcome = AuditOutcome.Success,
        }, cancellationToken);

    private sealed record StagedRestore(string Receipt, Guid? UserId, DateTimeOffset ExpiresAt);

    /// <summary>确认恢复时提交暂存回执和当前密码。</summary>
    public sealed record ApplyRequest(string Receipt, string Password);

    /// <summary>查询恢复状态的短期回执。</summary>
    public sealed record ReceiptRequest(string Receipt);

    /// <summary>用当前管理员密码确认接管。</summary>
    public sealed record ActivateRequest(string Password, bool SourceStopped);
}

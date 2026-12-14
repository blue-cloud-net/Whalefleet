using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using Whalefleet.Application.Auth;
using Whalefleet.Application.Common;
using Whalefleet.Core.Auditing;

using Xunit;

namespace Whalefleet.IntegrationTests.Auth;

/// <summary>
/// 刷新令牌重放事件的审计记录测试。
/// </summary>
/// <remarks>
/// <para><b>为什么钉这一条</b>：重放检测发生在「令牌已失效、请求上下文里没有用户」的时刻，
/// 所以这条审计的 <c>ActorName</c> 不是从 <c>ICurrentUser</c> 取的，而是显式传的。
/// 早先传的是 <c>userId.ToString("D")</c>——审计页的「操作人」列于是混着
/// <c>admin</c> 与一整段裸 UUID，排查「谁的重放令牌被撤销了」还得再查一次用户表。</para>
/// <para>这里跑**真实**链路（真实 SQLite + 真实 Argon2 + 真实 JWT）：要验证的正是
/// 「重放 → 撤销全部会话 → 写审计」这条编排，用桩替换掉仓储就验证不到落库内容。</para>
/// </remarks>
public sealed class RefreshTokenReplayAuditTests
{
    [Fact]
    public async Task 刷新令牌重放_审计里的操作者名是用户名而不是裸Guid()
    {
        await using var host = new AuthTestHost();
        await host.InitializeAsync();
        var userId = await host.CreateUserAsync("admin");

        var service = host.CreateAuthService();

        // 登录拿一对令牌；再用刷新令牌原地轮换一次，让旧哈希落到 previous_token_hash。
        var login = await service.LoginAsync(
            new LoginRequest { Username = "admin", Password = AuthTestHost._password },
            "203.0.113.7");
        await service.RefreshAsync(login.RefreshToken);

        // 再拿**旧的**刷新令牌来用 → 命中 previous_token_hash → 判定为重放。
        var act = () => service.RefreshAsync(login.RefreshToken);
        await act.Should().ThrowAsync<BusinessException>();

        var logs = await ReadReplayLogsAsync(host);
        logs.Should().HaveCount(1, "重放应当只写一条认证审计");

        var actorName = logs[0].ActorName;
        actorName.Should().Be("admin", "操作者名应当是用户名，而不是一串主键");
        actorName.Should().NotContain(userId.ToString("D"));
    }

    [Fact]
    public async Task 刷新令牌重放_审计记录里的操作者Id仍是用户主键()
    {
        await using var host = new AuthTestHost();
        await host.InitializeAsync();
        var userId = await host.CreateUserAsync("admin");

        var service = host.CreateAuthService();

        var login = await service.LoginAsync(
            new LoginRequest { Username = "admin", Password = AuthTestHost._password },
            "203.0.113.7");
        await service.RefreshAsync(login.RefreshToken);

        var act = () => service.RefreshAsync(login.RefreshToken);
        await act.Should().ThrowAsync<BusinessException>();

        var logs = await ReadReplayLogsAsync(host);
        logs.Should().HaveCount(1);
        logs[0].ActorId.Should().Be(userId, "名字换成用户名后，主键仍要留在 ActorId 里");
    }

    /// <summary>
    /// 读出本次会话里「刷新令牌被重放」那条审计。
    /// </summary>
    private static async Task<IReadOnlyList<AuditLog>> ReadReplayLogsAsync(AuthTestHost host)
    {
        var repository = host.Services.GetRequiredService<IAuditLogRepository>();

        return await repository.ListAsync(
            new AuditLogFilter
            {
                Category = AuditCategory.Authentication,
                Action = AuditActions.RefreshTokenReplayed,
            },
            0,
            10);
    }
}

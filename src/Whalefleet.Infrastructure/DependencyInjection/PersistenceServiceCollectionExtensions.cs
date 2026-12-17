using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Persistence;
using Whalefleet.Core.Alerting;
using Whalefleet.Core.Auditing;
using Whalefleet.Core.Auth;
using Whalefleet.Core.Composes;
using Whalefleet.Core.Hosts;
using Whalefleet.Core.Images;
using Whalefleet.Core.Permissions;
using Whalefleet.Core.Repositories;
using Whalefleet.Core.Teams;
using Whalefleet.Core.Users;
using Whalefleet.Core.Variables;
using Whalefleet.Core.Webhooks;
using Whalefleet.Infrastructure.Persistence;
using Whalefleet.Infrastructure.Persistence.Alerting;
using Whalefleet.Infrastructure.Persistence.Auditing;
using Whalefleet.Infrastructure.Persistence.Auth;
using Whalefleet.Infrastructure.Persistence.Composes;
using Whalefleet.Infrastructure.Persistence.Hosts;
using Whalefleet.Infrastructure.Persistence.Images;
using Whalefleet.Infrastructure.Persistence.Permissions;
using Whalefleet.Infrastructure.Persistence.Repositories;
using Whalefleet.Infrastructure.Persistence.Teams;
using Whalefleet.Infrastructure.Persistence.Users;
using Whalefleet.Infrastructure.Persistence.Variables;
using Whalefleet.Infrastructure.Persistence.Webhooks;

namespace Whalefleet.Infrastructure.DependencyInjection;

/// <summary>
/// 持久化层服务注册扩展（SQLite + Dapper）。
/// </summary>
/// <remarks>
/// <para><b>生命周期</b>：连接工厂、迁移器、初始化器都是单例（无请求状态，且缓存成本高）；
/// 仓储是 <b>Scoped</b>——它们依赖 <see cref="ICurrentUser"/>，后者的取值来自当前请求。</para>
/// <para><b><see cref="ICurrentUser"/> 用 <c>TryAdd</c></b>：0.0.3 先给出「无登录用户」的占位实现，
/// 0.0.4 认证落地后由 Api 层用 <c>IServiceCollection.Replace</c> 覆盖。
/// 注意 <c>TryAdd</c> <b>不会</b>覆盖已注册项，因此覆盖必须用 <c>Replace</c>。</para>
/// <para><b>配置校验</b>：数据库路径为空、超时非正数都在<b>启动时</b>失败（<c>ValidateOnStart</c>），
/// 而不是拖到第一次查询。</para>
/// </remarks>
public static class PersistenceServiceCollectionExtensions
{
    /// <summary>
    /// 注册持久化层服务。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="configuration">配置根（读取 <c>Persistence</c> 配置节）。</param>
    /// <returns>同一 <see cref="IServiceCollection"/> 实例。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public static IServiceCollection AddPersistence(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services
            .AddOptions<SqliteOptions>()
            .Bind(configuration.GetSection(SqliteOptions.SectionName))
            .Validate(
                options => !String.IsNullOrWhiteSpace(options.DatabasePath),
                "Persistence:DatabasePath 不能为空")
            .Validate(
                options => options.CommandTimeoutSeconds > 0,
                "Persistence:CommandTimeoutSeconds 必须大于 0")
            .ValidateOnStart();

        services.AddSingleton<IDbConnectionFactory, SqliteConnectionFactory>();
        services.AddSingleton<SqliteSchemaMigrator>();
        var defaultHostEndpoint = configuration["Docker:Host:Default"];
        services.AddSingleton<IDatabaseInitializer>(provider => new DatabaseInitializer(
            provider.GetRequiredService<IDbConnectionFactory>(),
            provider.GetRequiredService<SqliteSchemaMigrator>(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<ILogger<DatabaseInitializer>>(),
            defaultHostEndpoint));

        // 健康检查：探针只验证「能开连接、能执行语句」，不触碰业务表，
        // 因此不会与迁移争锁，也能在表尚未建好时给出可诊断的结论。
        //
        // 必须走 `AddCheck(name)` 而不能直接注册 `IHealthCheck`：后者会以
        // **实现类的全名**作为注册项名字（而非我们声明的 CheckName），
        // 而 `HealthCheckService` 按名字索引检查结果——
        // 结果是 /healthz 永远查不到那一项，只能回退成 unhealthy。
        services.AddHealthChecks().AddCheck<SqliteHealthCheck>(
            SqliteHealthCheck._checkName,
            failureStatus: HealthStatus.Unhealthy,
            tags: ["ready"]);

        // 0.0.3 尚无认证：审计人一律落到默认值哨兵（Guid.Empty = 系统操作）。
        services.TryAddSingleton<ICurrentUser, SystemCurrentUser>();

        // 0.9.0 审计用的来源 IP：无请求上下文时返回 null（不编造占位值）。
        // Api 层会用基于 HttpContext 的实现替换它。
        services.TryAddSingleton<ICurrentClientIp, SystemCurrentClientIp>();

        services.AddScoped<IRoleRepository, SqliteRoleRepository>();
        services.AddScoped<IUserRepository, SqliteUserRepository>();
        services.AddScoped<IHostRepository, SqliteHostRepository>();
        services.AddScoped<IHostGroupRepository, SqliteHostGroupRepository>();
        services.AddScoped<IHostTagRepository, SqliteHostTagRepository>();
        services.AddScoped<IRefreshTokenRepository, SqliteRefreshTokenRepository>();
        services.AddScoped<IUserRoleAssignmentRepository, SqliteUserRoleAssignmentRepository>();
        services.AddScoped<IRepositoryCredentialRepository, SqliteRepositoryCredentialRepository>();

        // 编排 Compose 项目（0.10.0）：存 Compose YAML 原文与 Webhook 令牌哈希。
        services.AddScoped<IComposeProjectRepository, SqliteComposeProjectRepository>();

        // 环境变量（0.15.0）：全局变量与 Compose 项目级变量；值只存密文。
        services.AddScoped<IEnvVariableRepository, SqliteEnvVariableRepository>();

        // 容器重建 Webhook（0.15.0）：令牌只存 SHA-256 哈希，绑「主机 + 容器名」。
        services.AddScoped<IContainerWebhookRepository, SqliteContainerWebhookRepository>();
        services.AddScoped<IImageUpdatePolicyRepository, SqliteImageUpdatePolicyRepository>();

        // 审计日志（0.9.0）：只追加 + 只查，因此不派生 RepositoryBase（那个基类带更新与软删除）。
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();

        // 告警与通知（0.11.0）：规则 / 渠道是配置（软删除），事件与通知是只增事实。
        services.AddScoped<IAlertRuleRepository, SqliteAlertRuleRepository>();
        services.AddScoped<IAlertRuleChannelRepository, SqliteAlertRuleChannelRepository>();
        services.AddScoped<IAlertEventRepository, SqliteAlertEventRepository>();
        services.AddScoped<INotificationChannelRepository, SqliteNotificationChannelRepository>();
        services.AddScoped<INotificationRepository, SqliteNotificationRepository>();

        // 团队（0.13.0）：花名册、成员关系与团队角色授权（权限上限）。
        services.AddScoped<ITeamRepository, SqliteTeamRepository>();
        services.AddScoped<ITeamMemberRepository, SqliteTeamMemberRepository>();
        services.AddScoped<ITeamRoleAssignmentRepository, SqliteTeamRoleAssignmentRepository>();

        return services;
    }
}

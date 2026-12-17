using System.Text;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Notify;
using Whalefleet.Application.Abstractions.Metrics;
using Whalefleet.Application.Abstractions.Persistence;
using Whalefleet.Application.Abstractions.Terminal;
using Whalefleet.Application.Alerting;
using Whalefleet.Application.Images;
using Whalefleet.Core.Auth;
using Whalefleet.Infrastructure.Agents;
using Whalefleet.Infrastructure.Docker;
using Whalefleet.Infrastructure.Metrics;
using Whalefleet.Infrastructure.Persistence;
using Whalefleet.Infrastructure.Persistence.Auth;
using Whalefleet.Infrastructure.Permissions;
using Whalefleet.Infrastructure.Security;
using Whalefleet.Infrastructure.Sessions;

namespace Whalefleet.Infrastructure.DependencyInjection;

/// <summary>
/// Infrastructure 层服务注册扩展。
/// </summary>
public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// 注册 Infrastructure 层服务：
    /// - <see cref="DockerClientFactoryOptions"/>（绑定 <c>Docker</c> 配置节，含启动时校验）
    /// - <see cref="IDockerClientFactory"/> → <see cref="DockerClientFactory"/>（Singleton，无状态）
    /// - <see cref="IDockerClientPool"/> / <see cref="IDockerClientPoolMaintenance"/> /
    ///   <see cref="DockerClientPool"/>（Singleton，三者是<b>同一实例</b>）
    /// - <see cref="IDockerHostAccessor"/> → <see cref="DockerHostAccessor"/>（Scoped）
    /// - <see cref="DockerClientPoolReaper"/>（后台空闲回收）
    /// - <see cref="TimeProvider"/>（若调用方尚未注册）
    /// </summary>
    /// <remarks>
    /// <para><b>池为什么必须是单例</b>：客户端要跨请求存活，否则「切换主机不重建连接」
    /// 就退化成了每次请求重连。</para>
    /// <para><b>访问器为什么是 Scoped</b>：它依赖 Scoped 的主机仓储（其取值来自当前请求）。
    /// 池只接受连接描述、不查数据库，因此以单例注册不会构成「捕获依赖」。</para>
    /// <para><b>配置校验</b>：池策略（空闲超时 / 扫描间隔）非法会在<b>启动时</b>失败
    /// （<c>ValidateOnStart</c>）。主机<b>不</b>来自配置——它们是 <c>hosts</c> 表里的数据。</para>
    /// </remarks>
    /// <param name="services">服务集合。</param>
    /// <param name="configuration">配置根。</param>
    /// <returns>同一 <see cref="IServiceCollection"/> 实例。</returns>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services
            .AddOptions<DockerClientFactoryOptions>()
            .Bind(configuration.GetSection(DockerClientFactoryOptions.SectionName))
            .Validate(
                options => options.Pool.IdleTimeout >= TimeSpan.Zero
                    && options.Pool.ReapInterval >= TimeSpan.Zero,
                "Docker:Pool 的 IdleTimeout / ReapInterval 不能为负值")
            .ValidateOnStart();

        // 工厂是无状态的纯构建器，单独注册即可。
        services.AddSingleton<IDockerClientFactory, DockerClientFactory>();

        // 池本体只注册一次，再以三个身份暴露同一实例：
        // 业务侧用 IDockerClientPool，后台回收任务用 IDockerClientPoolMaintenance，
        // 直接构造（如测试）用具体类型。**不能**写成多个 AddSingleton<TInterface, DockerClientPool>()
        // ——那会创建多个互不相识的实例，回收任务将操作不到真正在用的那份池。
        services.AddSingleton<DockerClientPool>();
        services.AddSingleton<IDockerClientPool>(static provider => provider.GetRequiredService<DockerClientPool>());
        services.AddSingleton<IDockerClientPoolMaintenance>(
            static provider => provider.GetRequiredService<DockerClientPool>());

        // 指标仓储（0.19.0）：进程内单例，是所有埋点的唯一出口。
        // 刻意放在 Infrastructure 层——注册表要实现 Prometheus 文本渲染，
        // 而 Application 层只认 IMetricsRegistry 抽象，不该知道任何实现细节。
        // 注册**进程级共享实例**（不是每次 new）：静态调用点（DockerErrorTranslator）
        // 通过 MetricsSink 写入的必须是同一个仓储，否则同一进程的指标会分裂成两半。
        services.AddSingleton<IMetricsRegistry>(MetricsRegistry.Shared);

        // 宿主机指标存储（0.19.0）：进程内单例，保留最近一次采样与 60 点环形缓冲。
        // 以两个身份暴露同一实例：基础设施侧用它写指标，应用侧通过只读抽象读。
        services.AddSingleton<HostMetricsStore>();
        services.AddSingleton<IHostMetricsStore>(static provider => provider.GetRequiredService<HostMetricsStore>());

        // 平台本地宿主机指标采集器（0.19 阶段二）：读 /proc 与探针目录。
        // 单例：它本身无状态（每次采集重新读文件），但选项对象是单例，
        // 所以挂在容器里能避免每次采样都重新解析一遍配置。
        services.AddSingleton<LocalHostMetricsCollector>();

        // 时间源：池用它判定空闲，回收任务用它驱动定时器。测试可覆盖为假时间。
        services.TryAddSingleton(TimeProvider.System);

        services.AddHostedService<DockerClientPoolReaper>();

        // 容器事件监听（0.5.0）：后台服务，每台主机一条 Docker events 长连接。
        // 依赖 Scoped 的主机仓储与访问器 → 内部自开作用域。
        services.AddHostedService<Realtime.ContainerEventWatcher>();

        // 主机访问器是 Scoped（依赖 Scoped 的主机仓储）；池是 Singleton——
        // 二者生命周期不同，故「解析主机」与「池化客户端」分属两层。
        services.AddScoped<IDockerHostAccessor, DockerHostAccessor>();

        // 资源级权限校验：Scoped（角色判定来自当前请求）。当前只做 host 可见性且默认拒绝，
        // 逐资源授权表在 0.1.0 落地后本实现改为查表。
        services.AddScoped<IPermissionChecker, PermissionChecker>();
        services.AddScoped<IContainerPermissionChecker, ContainerPermissionChecker>();

        // 团队权限上限解析器（0.13.0）：仓储之上的只读适配器，与 PermissionChecker 同层。
        services.AddScoped<ITeamPermissionResolver, TeamPermissionResolver>();
        services.AddScoped<IContainerAssignmentStore, SqliteContainerAssignmentStore>();
        services.AddScoped<IAuthorizationSettingsStore, SqliteAuthorizationSettingsStore>();

        // 会话管理（0.13.0）：
        //   * 安全策略存储 —— Scoped（读的是数据库）。
        //   * 会话状态缓存 —— **Singleton**：它的全部价值就是在多个请求之间复用，
        //     做成 Scoped 等于每个请求都重新查一次库，退化成没有缓存。
        //   * 清理队列 —— Singleton（生产者与消费者必须在同一个实例上）。
        services.AddScoped<ISecuritySettingsStore, SqliteSecuritySettingsStore>();
        services.AddScoped<IUserPreferencesStore, SqliteUserPreferencesStore>();
        services.AddScoped<ISiteSettingsStore, SqliteSiteSettingsStore>();
        services.AddSingleton<ISessionStatusCache, SessionStatusCache>();
        services.AddSingleton<SessionCleanupQueue>();
        services.AddSingleton<ISessionCleanupQueue>(static provider =>
            provider.GetRequiredService<SessionCleanupQueue>());
        services.AddHostedService<SessionCleanupWorker>();

        // 密码哈希（Argon2id）：参数越界在启动时即失败（ValidateOnStart），
        // 而不是拖到第一次登录。哈希器无状态，故为 Singleton。
        services
            .AddOptions<Argon2Options>()
            .Bind(configuration.GetSection(Argon2Options.SectionName))
            .Validate(
                static options => IsValidArgon2Options(options),
                "Security:Argon2 参数越界：内存须 ≥ 8 × 并行度，各字段须在 PasswordHash 允许的范围内")
            .ValidateOnStart();

        services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();

        // 初始管理员引导（0.0.4，原属部署迭代）：注册为单例，与 DatabaseInitializer 同属启动阶段。
        services.AddSingleton<IAdminBootstrapper, AdminBootstrapper>();

        // 密钥存储（数据卷上的 jwt.key / initial-admin.txt）：无状态，Singleton。
        // 先于 JwtOptions 注册——后置配置要在首次读取 JwtOptions.Value 时用到它。
        services.AddSingleton<SecretFileStore>();
        services.AddSingleton<ISecretProvider>(static provider =>
            provider.GetRequiredService<SecretFileStore>());

        // 令牌服务（0.0.4）：HS256 签名密钥优先取环境变量，缺失时自动生成并持久化到数据目录。
        // 刻意用 IPostConfigureOptions（而非 IConfigureOptions）：它排在 Bind **之后**执行，
        // 因此后置配置能可靠地看到"配置里到底有没有给密钥"，只在确实缺失时才补。
        services.AddSingleton<IPostConfigureOptions<JwtOptions>, JwtSecretPostConfigure>();

        services
            .AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .Validate(
                static options => IsValidJwtOptions(options),
                $"Jwt:Secret 不足 {JwtOptions.MinSecretLengthBytes} 字节（显式配置时），或 AccessTokenLifetime / RefreshTokenLifetime 非正值")
            .ValidateOnStart();

        // 初始管理员引导配置（0.0.4，原属部署迭代）。
        // 刻意不加 ValidateOnStart：它只在 users 表为空时才有意义，
        // 强行校验会让「已经建过账号、但环境里残留了弱密码变量」的环境起不来。
        services
            .AddOptions<AdminOptions>()
            .Bind(configuration.GetSection(AdminOptions.SectionName));

        services.AddSingleton<ITokenService, JwtTokenService>();

        // terminal token（0.8.0）：与 access token 共用签名密钥，但 audience 是独立的
        // （`whalefleet-terminal`），因此主鉴权会在校验 audience 时直接拒绝它。
        // 详见 JwtTerminalTokenService 的 remarks。
        services.AddSingleton<ITerminalTokenService, JwtTerminalTokenService>();

        // 仓库凭据加密（0.4.0）：密钥文件（registry.key）与 JWT 密钥同机制——
        // 落盘、0600、生成一次后复用。两者**分开**是为了「泄漏 JWT 密钥 ≠ 能解出口令」。
        services.AddSingleton<RepositorySecretKeyStore>();

        // 同一个实例以两个接口暴露：仓库口令（历史接口）与通用敏感文本（通知渠道）。
        // 两者共用 repository.key，该文件已纳入备份脚本；不要再新增一个密钥文件。
        services.AddSingleton<RepositorySecretProtector>();
        services.AddSingleton<IRepositorySecretProtector>(static provider =>
            provider.GetRequiredService<RepositorySecretProtector>());
        services.AddSingleton<ISecretProtector>(static provider =>
            provider.GetRequiredService<RepositorySecretProtector>());

        // 告警与通知（0.11.0）：选项绑定与启动校验放在基础设施层——
        // 它们由后台服务与适配器消费，而应用层不引入配置绑定包（与 RealtimeOptions 同口径）。
        services
            .AddOptions<AlertsOptions>()
            .Bind(configuration.GetSection(AlertsOptions.SectionName))
            .Validate(
                static options => options.IsValid(),
                "Alerts 配置非法：评估间隔 / 同步间隔 / 监控上限 / 保留天数必须为正值")
            .ValidateOnStart();

        services
            .AddOptions<NotificationsOptions>()
            .Bind(configuration.GetSection(NotificationsOptions.SectionName))
            .Validate(
                static options => options.IsValid(),
                "Notifications 配置非法：Webhook 超时须为正、SMTP 端口须在 1-65535 之间")
            .ValidateOnStart();

        // 镜像自动更新（0.15.0）：绑定与校验同样放在基础设施层（与 Alerts 同口径）。
        services
            .AddOptions<ImageUpdatesOptions>()
            .Bind(configuration.GetSection(ImageUpdatesOptions.SectionName))
            .Validate(
                static options => options.IsValid(),
                "ImageUpdates 配置非法：扫描周期须为正、抖动不得为负、单轮上限须为正")
            .ValidateOnStart();

        services.AddHttpClient("notify");
        services.AddSingleton<IWebhookSender, WebhookSender>();
        services.AddSingleton<IEmailSender, SmtpEmailSender>();

        // 仓库连通性探测（0.4.0）：发 HTTPS 请求，需要 HttpClient 工厂托管连接池。
        // 不手写 new HttpClient()——那会让 DNS 变更在长时间运行的实例上失效。
        services.AddHttpClient();
        services.AddSingleton<IRepositoryConnectivityProbe, RepositoryConnectivityProbe>();

        // 仓库清单探测（0.15.0）：同样只发 HTTP 请求，因此同样走 HttpClient 工厂。
        // ⚠️ **必须是 Scoped**：它要按地址解出仓库凭据，而凭据解析（含解密）是
        // Scoped 的。注册成 Singleton 会在宿主启动的作用域校验阶段直接报
        // 「Cannot consume scoped service from singleton」——而且报得很晚
        // （首个请求之前），症状是「所有集成测试一起挂」。
        services.AddScoped<IRegistryManifestProbe, RegistryManifestProbe>();

        // 登录失败计数：内存缓存（AddMemoryCache 重复调用安全，返回同一实例）。
        services.AddMemoryCache();
        services.AddSingleton<ILoginAttemptTracker, InMemoryLoginAttemptTracker>();

        // 持久化（SQLite + Dapper）：连接工厂、架构迁移、仓储。
        // 数据库的实际初始化（迁移 / WAL / 种子）由宿主在启动阶段显式调用
        // IDatabaseInitializer，不在 DI 注册期执行。
        services.AddPersistence(configuration);

        return services;
    }

    /// <summary>
    /// 校验 Argon2 参数是否合法。
    /// </summary>
    /// <remarks>
    /// <para>刻意<b>复用</b> <see cref="PasswordHash.Create"/> 的校验规则，而不是在此重写一套范围判断——
    /// 两处规则一旦漂移，就会出现「启动校验通过、首次登录却抛异常」的错位。</para>
    /// <para>先用显式边界拦住长度字段，避免极小/极大的长度值在构造探测数组时先抛
    /// <see cref="OverflowException"/>（那不属于参数越界的语义）。</para>
    /// </remarks>
    /// <param name="options">待校验的选项。</param>
    /// <returns>合法返回 <see langword="true"/>。</returns>
    private static bool IsValidArgon2Options(Argon2Options options)
    {
        if (options.SaltSizeBytes is < PasswordHash.MinSaltLength or > PasswordHash.MaxSaltLength
            || options.HashSizeBytes is < PasswordHash.MinDigestLength or > PasswordHash.MaxDigestLength)
        {
            return false;
        }

        try
        {
            // 返回值只是用来触发一次完整校验，不参与任何计算。
            _ = PasswordHash.Create(
                options.MemorySizeKiB,
                options.Iterations,
                options.Parallelism,
                new byte[options.SaltSizeBytes],
                new byte[options.HashSizeBytes]);

            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// 校验 JWT 配置是否合法。
    /// </summary>
    /// <param name="options">待校验的选项。</param>
    /// <returns>合法返回 <see langword="true"/>。</returns>
    /// <remarks>
    /// 密钥<b>缺失</b>不算非法：<see cref="JwtSecretPostConfigure"/> 会在校验之前把它补齐。
    /// 但若部署方<b>显式</b>配置了一个过短的密钥，则必须失败——
    /// 那通常是把弱口令当密钥用，静默接受等于放任签名强度不足。
    /// </remarks>
    private static bool IsValidJwtOptions(JwtOptions options) =>
        !String.IsNullOrWhiteSpace(options.Secret)
        && Encoding.UTF8.GetByteCount(options.Secret) >= JwtOptions.MinSecretLengthBytes
        && options.AccessTokenLifetime > TimeSpan.Zero
        && options.RefreshTokenLifetime > TimeSpan.Zero
        && options.RefreshTokenSizeBytes > 0;
}

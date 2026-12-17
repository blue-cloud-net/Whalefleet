namespace Whalefleet.Core.Auditing;

/// <summary>
/// 审计动作标识与目标类型的<b>字符串常量表</b>。
/// </summary>
/// <remarks>
/// <para><b>为什么是字符串常量而不是枚举</b>：审计记录是<b>历史事实</b>。
/// 枚举一旦重构（改名、拆分、删项），旧数据就再也解释不出来了——
/// 而审计的全部价值恰恰在「半年后还能读懂当时发生了什么」。
/// 字符串落库后，代码怎么改都不影响已写入的事实。</para>
/// <para><b>代价与对冲</b>：失去编译期的穷举检查，因此界面上用
/// <c>Record&lt;string, string&gt;</c> 做「动作 → i18n key」映射，
/// <b>并且一定带回退</b>（未登记的动作原样显示）——新增动作而忘了加翻译时，
/// 用户看到的是一串英文标识，而不是空白。</para>
/// <para><b>命名口径</b>：<c>域.对象.动作</c>，全小写、点分隔。域与权限目录的前缀保持一致
/// （<c>container.*</c> / <c>role.*</c>），便于按域筛选。</para>
/// </remarks>
public static class AuditActions
{
    /// <summary>
    /// 导出平台备份。
    /// </summary>
    public const string PlatformBackupExport = "platform.backup.export";

    /// <summary>
    /// 确认恢复平台备份。
    /// </summary>
    public const string PlatformBackupApply = "platform.backup.apply";

    /// <summary>
    /// 确认恢复实例接管。
    /// </summary>
    public const string PlatformBackupActivate = "platform.backup.activate";

    #region 认证（category = Authentication）

    /// <summary>
    /// 登录（成功 / 凭据错误 / 限流三态，由 outcome 区分）。
    /// </summary>
    public const string Login = "auth.login";

    /// <summary>
    /// 登出（撤销当前刷新令牌）。
    /// </summary>
    public const string Logout = "auth.logout";

    /// <summary>
    /// 刷新令牌被重放（旧令牌再次使用 → 该用户全部会话被撤销）。
    /// </summary>
    public const string RefreshTokenReplayed = "auth.refresh.replayed";

    #endregion

    #region 容器

    /// <summary>
    /// 容器详情（<b>敏感读</b>：响应里含 env，而 env 常含密码与 token）。
    /// </summary>
    public const string ContainerInspect = "container.inspect";

    /// <summary>
    /// 下载容器日志（<b>敏感读</b>：日志可能含内部地址与凭据）。
    /// </summary>
    public const string ContainerLogsDownload = "container.logs.download";

    /// <summary>
    /// 交互式终端会话（<b>敏感读</b>：会话内可直接改动容器）。
    /// </summary>
    public const string ContainerExec = "container.exec";

    /// <summary>
    /// 创建容器。
    /// </summary>
    public const string ContainerCreate = "container.create";

    /// <summary>
    /// 启动容器。
    /// </summary>
    public const string ContainerStart = "container.start";

    /// <summary>
    /// 停止容器。
    /// </summary>
    public const string ContainerStop = "container.stop";

    /// <summary>
    /// 重启容器。
    /// </summary>
    public const string ContainerRestart = "container.restart";

    /// <summary>
    /// 终止容器（发信号）。
    /// </summary>
    public const string ContainerKill = "container.kill";

    /// <summary>
    /// 暂停容器。
    /// </summary>
    public const string ContainerPause = "container.pause";

    /// <summary>
    /// 恢复容器。
    /// </summary>
    public const string ContainerResume = "container.resume";

    /// <summary>
    /// 删除容器。
    /// </summary>
    public const string ContainerRemove = "container.remove";

    /// <summary>
    /// 重建容器（编辑并重建 / 追加挂载）。
    /// </summary>
    public const string ContainerRecreate = "container.recreate";

    /// <summary>
    /// 重命名容器。
    /// </summary>
    public const string ContainerRename = "container.rename";

    /// <summary>
    /// 热更新容器（重启策略 / 资源限制）。
    /// </summary>
    public const string ContainerUpdate = "container.update";

    /// <summary>
    /// 复制容器。
    /// </summary>
    public const string ContainerDuplicate = "container.duplicate";

    /// <summary>
    /// 导出容器文件系统（0.14.0）。
    /// </summary>
    public const string ContainerExport = "container.export";

    /// <summary>
    /// 导入容器文件系统为镜像（0.14.0）。
    /// </summary>
    public const string ContainerImport = "container.import";

    /// <summary>
    /// 提交容器为镜像（0.14.0）。
    /// </summary>
    public const string ContainerCommit = "container.commit";

    /// <summary>
    /// 浏览容器文件系统（0.14.0）。
    /// </summary>
    public const string ContainerFilesBrowse = "container.files.browse";

    /// <summary>
    /// 下载容器内的文件（0.14.0）。
    /// </summary>
    public const string ContainerFilesDownload = "container.files.download";

    /// <summary>
    /// 写入容器内的文件（0.14.0）。
    /// </summary>
    public const string ContainerFilesWrite = "container.files.write";

    #endregion

    #region 镜像

    /// <summary>
    /// 拉取镜像。
    /// </summary>
    public const string ImagePull = "image.pull";

    /// <summary>
    /// 构建镜像。
    /// </summary>
    public const string ImageBuild = "image.build";

    /// <summary>
    /// 推送镜像。
    /// </summary>
    public const string ImagePush = "image.push";

    /// <summary>
    /// 给镜像打标签。
    /// </summary>
    public const string ImageTag = "image.tag";

    /// <summary>
    /// 删除镜像。
    /// </summary>
    public const string ImageRemove = "image.remove";

    /// <summary>
    /// 清理镜像。
    /// </summary>
    public const string ImagePrune = "image.prune";

    /// <summary>
    /// 导出镜像（0.14.0）。
    /// </summary>
    public const string ImageExport = "image.export";

    /// <summary>
    /// 导入镜像（0.14.0）。
    /// </summary>
    public const string ImageImport = "image.import";

    #endregion

    #region 数据卷 / 网络

    /// <summary>
    /// 创建数据卷。
    /// </summary>
    public const string VolumeCreate = "volume.create";

    /// <summary>
    /// 删除数据卷。
    /// </summary>
    public const string VolumeRemove = "volume.remove";

    /// <summary>
    /// 清理数据卷。
    /// </summary>
    public const string VolumePrune = "volume.prune";

    /// <summary>
    /// 浏览卷内文件（0.14.0）。
    /// </summary>
    public const string VolumeFilesBrowse = "volume.files.browse";

    /// <summary>
    /// 下载卷内文件（0.14.0）。
    /// </summary>
    public const string VolumeFilesDownload = "volume.files.download";

    /// <summary>
    /// 写入卷内文件（0.14.0）。
    /// </summary>
    public const string VolumeFilesWrite = "volume.files.write";

    /// <summary>
    /// 创建网络。
    /// </summary>
    public const string NetworkCreate = "network.create";

    /// <summary>
    /// 删除网络。
    /// </summary>
    public const string NetworkRemove = "network.remove";

    /// <summary>
    /// 容器接入网络。
    /// </summary>
    public const string NetworkConnect = "network.connect";

    /// <summary>
    /// 容器断开网络。
    /// </summary>
    public const string NetworkDisconnect = "network.disconnect";

    #endregion

    #region 编排 ComposeProject

    /// <summary>
    /// 部署 Compose 项目。
    /// </summary>
    public const string ComposeDeploy = "compose.deploy";

    /// <summary>
    /// 更新 Compose 项目（重新应用 YAML）。
    /// </summary>
    public const string ComposeUpdate = "compose.update";

    /// <summary>
    /// 停止 Compose 项目（停掉全部服务，容器保留）。
    /// </summary>
    public const string ComposeStop = "compose.stop";

    /// <summary>
    /// 删除 Compose 项目。
    /// </summary>
    public const string ComposeRemove = "compose.remove";

    /// <summary>
    /// 导出 Compose 项目的 YAML（0.14.0）。
    /// </summary>
    public const string ComposeExport = "compose.export";

    /// <summary>
    /// 由 Webhook 触发重放已保存的 YAML。
    /// </summary>
    /// <remarks>
    /// <b>与 <see cref="ComposeDeploy"/> / <see cref="ComposeUpdate"/> 分开</b>：
    /// 触发来源（人点按钮 vs CI 回调）在事后追责时是完全不同的两件事，
    /// 而审计的全部价值恰恰在于「半年后还能读懂当时发生了什么」。
    /// </remarks>
    public const string ComposeWebhookReload = "compose.webhook.reload";

    /// <summary>
    /// 生成或轮换 Webhook 令牌。
    /// </summary>
    public const string ComposeWebhookRotate = "compose.webhook.rotate";

    /// <summary>
    /// 吊销 Webhook 令牌。
    /// </summary>
    public const string ComposeWebhookRevoke = "compose.webhook.revoke";

    #endregion

    #region 主机

    /// <summary>
    /// 新增主机。
    /// </summary>
    public const string HostCreate = "host.create";

    /// <summary>
    /// 修改主机。
    /// </summary>
    public const string HostUpdate = "host.update";

    /// <summary>
    /// 删除主机。
    /// </summary>
    public const string HostRemove = "host.remove";

    #endregion

    #region 用户与角色

    /// <summary>
    /// 创建用户。
    /// </summary>
    public const string UserCreate = "user.create";

    /// <summary>
    /// 删除用户。
    /// </summary>
    public const string UserRemove = "user.remove";

    /// <summary>
    /// 修改密码。
    /// </summary>
    public const string UserUpdatePassword = "user.update-password";

    /// <summary>
    /// 启用账号（0.13.0）。
    /// </summary>
    public const string UserEnable = "user.enable";

    /// <summary>
    /// 停用账号（0.13.0）。
    /// </summary>
    public const string UserDisable = "user.disable";

    /// <summary>
    /// 吊销单个会话（0.13.0）。
    /// </summary>
    public const string UserSessionRevoke = "user.session-revoke";

    /// <summary>
    /// 吊销某用户的全部会话（0.13.0）。
    /// </summary>
    public const string UserSessionRevokeAll = "user.session-revoke-all";

    /// <summary>
    /// 创建团队（0.13.0）。
    /// </summary>
    public const string TeamCreate = "team.create";

    /// <summary>
    /// 修改团队（0.13.0）。
    /// </summary>
    public const string TeamUpdate = "team.update";

    /// <summary>
    /// 删除团队（0.13.0）。
    /// </summary>
    public const string TeamRemove = "team.remove";

    /// <summary>
    /// 添加团队成员（0.13.0）。
    /// </summary>
    public const string TeamMemberAdd = "team.member-add";

    /// <summary>
    /// 移除团队成员（0.13.0）。
    /// </summary>
    public const string TeamMemberRemove = "team.member-remove";

    /// <summary>
    /// 授予团队角色（权限上限，0.13.0）。
    /// </summary>
    public const string TeamRoleAssign = "team.role-assign";

    /// <summary>
    /// 撤销团队角色（权限上限，0.13.0）。
    /// </summary>
    public const string TeamRoleRevoke = "team.role-revoke";

    /// <summary>
    /// 把团队权限同步到成员的个人授权（0.13.0）。
    /// </summary>
    public const string TeamSync = "team.sync";

    /// <summary>
    /// 修改实例级安全策略（0.13.0）。
    /// </summary>
    public const string SecuritySettingsUpdate = "security.settings-update";

    /// <summary>
    /// 创建角色。
    /// </summary>
    public const string RoleCreate = "role.create";

    /// <summary>
    /// 修改角色。
    /// </summary>
    public const string RoleUpdate = "role.update";

    /// <summary>
    /// 删除角色。
    /// </summary>
    public const string RoleRemove = "role.remove";

    /// <summary>
    /// 覆盖角色的权限集。
    /// </summary>
    public const string RoleSetPermissions = "role.set-permissions";

    /// <summary>
    /// 授予角色（带作用域）。
    /// </summary>
    public const string RoleAssign = "role.assign";

    /// <summary>
    /// 撤销角色分配。
    /// </summary>
    public const string RoleRevoke = "role.revoke";

    #endregion

    #region 审计自身

    /// <summary>
    /// 导出审计日志（<b>敏感读</b>：导出本身会把整份记录带走，必须留痕）。
    /// </summary>
    public const string AuditExport = "audit.export";

    /// <summary>
    /// 服务端错误兜底（中间件记录，无业务动作可归）。
    /// </summary>
    public const string HttpError = "http.error";

    #endregion

    #region 告警与通知

    /// <summary>
    /// 新增 / 修改 / 删除 / 启停告警规则。
    /// </summary>
    public const string AlertRuleUpdate = "alert.rule.update";

    /// <summary>
    /// 新增 / 修改 / 删除 / 测试通知渠道。
    /// </summary>
    public const string NotificationChannelUpdate = "alert.channel.update";

    #endregion

    #region 环境变量

    /// <summary>
    /// 新增 / 修改 / 删除环境变量。
    /// </summary>
    /// <remarks>
    /// <b>审计里只有变量名，没有值</b>：值是密钥或配置，
    /// 而审计日志会被采集器上报到集中式系统。
    /// </remarks>
    public const string VariableUpdate = "variable.update";

    #endregion

    #region 容器重建 Webhook

    /// <summary>
    /// 由 Webhook 触发的容器重建。
    /// </summary>
    public const string ContainerWebhookRecreate = "container.webhook.recreate";

    #endregion

    #region 镜像自动更新

    /// <summary>
    /// 镜像自动更新：拉取新版本并按策略重建容器。
    /// </summary>
    /// <remarks>
    /// <b>由后台扫描触发，不在任何请求作用域里</b>。它仍然要写审计——
    /// 「谁在什么时候换了生产环境跑的镜像」是必须能回答的问题，
    /// 而自动更新恰恰是唯一没有操作人的一次变更。
    /// </remarks>
    public const string ImageUpdateApply = "image.update.apply";

    /// <summary>
    /// 镜像自动更新策略的新增 / 修改 / 删除。
    /// </summary>
    public const string ImageUpdatePolicyChange = "image.update.policy";

    #endregion
}

/// <summary>
/// 审计目标的类型标识（<c>target_type</c> 列）。
/// </summary>
/// <remarks>
/// 与 <see cref="AuditActions"/> 同理用字符串：目标类型会随新资源产生，
/// 而历史记录里的类型名必须永远可读。
/// </remarks>
public static class AuditTargetTypes
{
    /// <summary>
    /// 容器。
    /// </summary>
    public const string Container = "container";

    /// <summary>
    /// 镜像。
    /// </summary>
    public const string Image = "image";

    /// <summary>
    /// 数据卷。
    /// </summary>
    public const string Volume = "volume";

    /// <summary>
    /// 网络。
    /// </summary>
    public const string Network = "network";

    /// <summary>
    /// 编排 Compose 项目。
    /// </summary>
    public const string Compose = "compose";

    /// <summary>
    /// 主机。
    /// </summary>
    public const string Host = "host";

    /// <summary>
    /// 用户。
    /// </summary>
    public const string User = "user";

    /// <summary>
    /// 角色。
    /// </summary>
    public const string Role = "role";

    /// <summary>
    /// 角色分配（主体是「用户 × 主机」这一对关系）。
    /// </summary>
    public const string RoleAssignment = "role-assignment";

    /// <summary>
    /// 会话 / 令牌。
    /// </summary>
    public const string Session = "session";

    /// <summary>
    /// 审计日志本身。
    /// </summary>
    public const string Audit = "audit";

    /// <summary>
    /// 环境变量（全局变量或 Compose 项目级变量）。
    /// </summary>
    public const string Variable = "variable";

    /// <summary>
    /// 告警规则。
    /// </summary>
    public const string AlertRule = "alert-rule";

    /// <summary>
    /// 通知渠道。
    /// </summary>
    public const string NotificationChannel = "notification-channel";

    /// <summary>
    /// 团队（0.13.0）。
    /// </summary>
    public const string Team = "team";

    /// <summary>
    /// 实例级安全策略（0.13.0）。
    /// </summary>
    public const string SecuritySettings = "security-settings";
}

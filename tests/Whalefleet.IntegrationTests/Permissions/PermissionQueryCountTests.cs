using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using Whalefleet.Application.Abstractions;
using Whalefleet.Core.Common;
using Whalefleet.Core.Hosts;
using Whalefleet.Core.Permissions;
using Whalefleet.Core.Teams;
using Whalefleet.Core.Users;
using Whalefleet.Infrastructure.Permissions;

using Xunit;

namespace Whalefleet.IntegrationTests.Permissions;

/// <summary>
/// 权限判定的<b>查询次数</b>回归测试——容器列表的 N+1 就是从这儿来的。
/// </summary>
/// <remarks>
/// <para><b>为什么放在集成测试项目</b>：被测的两个类是 <c>Infrastructure</c> 里的
/// <c>internal</c> 类，而 <c>Whalefleet.UnitTests</c> 按 AGENTS.md 不得引用
/// <c>Infrastructure</c>——单测项目里连这两个类型都拿不到。
/// 这里用桩仓储而不是真库：真库数不出「仓储被调了几次」，桩仓储每次调用 +1，
/// 断言就是断言那个数字。</para>
/// <para><b>这组用例守的是什么</b>：①「同一请求内多次判定只查一次库」；
/// ② 重构前后的作用域语义<b>逐字一致</b>（缓存不能把作用域判错）。</para>
/// </remarks>
public class PermissionQueryCountTests
{
    /// <summary>
    /// 同一请求内逐容器判定权限时，团队上限的底层仓储只查一次。
    /// </summary>
    [Fact]
    public async Task 同一请求内查多个容器_团队上限只查一次底层仓储()
    {
        var userId = Guid.NewGuid();
        var hostId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var teamRoleId = Guid.NewGuid();

        var members = new CountingTeamMemberRepository([teamId]);
        var teamAssignments = new CountingTeamRoleAssignmentRepository(
        [
            TeamRoleAssignment.Grant(Guid.NewGuid(), teamId, teamRoleId, hostId),
            TeamRoleAssignment.Grant(Guid.NewGuid(), teamId, teamRoleId, hostId, "container-0"),
        ]);
        var roles = new CountingRoleRepository(
            [Role.CreateBuiltIn(Guid.NewGuid(), Role.AdminName), Role.CreateBuiltIn(teamRoleId, "team-role")],
            teamRoleId,
            [Permission.ContainerRead, Permission.ContainerWrite]);
        var userAssignments = new CountingUserRoleAssignmentRepository([]);

        var resolver = new TeamPermissionResolver(
            members,
            teamAssignments,
            roles,
            userAssignments,
            NullLogger<TeamPermissionResolver>.Instance);

        for (var index = 0; index < 20; index++)
        {
            await resolver.GetCeilingAsync(userId, hostId, $"container-{index}");
        }

        members.ListTeamIdsByUsersCalls.Should().Be(1, "团队归属与容器无关，不该逐容器查一次");
        teamAssignments.ListByTeamsCalls.Should().Be(1, "团队授权与容器无关，不该逐容器查一次");
        userAssignments.ListByUserCalls.Should().Be(1, "管理员判定与容器无关，不该逐容器查一次");
        roles.FindByNameCalls.Should().Be(1, "内置 admin 角色只该查一次");
        roles.QueryListByIdsCalls.Should().Be(1, "角色只该查一次");
        roles.GetPermissionsCalls.Should().Be(1, "角色权限只该查一次");
    }

    /// <summary>
    /// 逐容器判定权限时，主机级有效权限只查一次。
    /// </summary>
    [Fact]
    public async Task 逐容器判定权限_主机有效权限只查一次()
    {
        var userId = Guid.NewGuid();
        var hostId = Guid.NewGuid();
        var teamRoleId = Guid.NewGuid();

        var members = new CountingTeamMemberRepository([Guid.NewGuid()]);
        var teamAssignments = new CountingTeamRoleAssignmentRepository(
        [
            TeamRoleAssignment.Grant(Guid.NewGuid(), Guid.NewGuid(), teamRoleId, hostId),
        ]);
        var roles = new CountingRoleRepository(
            [Role.CreateBuiltIn(Guid.NewGuid(), Role.AdminName), Role.CreateBuiltIn(teamRoleId, "team-role")],
            teamRoleId,
            [Permission.ContainerRead, Permission.ContainerWrite]);
        var userAssignments = new CountingUserRoleAssignmentRepository([]);
        var hostPermissions = new CountingPermissionChecker(
            new HashSet<string>(StringComparer.Ordinal) { Permission.ContainerRead, Permission.ContainerWrite });

        var checker = new ContainerPermissionChecker(
            hostPermissions,
            userAssignments,
            roles,
            new StubAuthorizationSettingsStore(),
            new TeamPermissionResolver(
                members,
                teamAssignments,
                roles,
                userAssignments,
                NullLogger<TeamPermissionResolver>.Instance));

        for (var index = 0; index < 20; index++)
        {
            await checker.GetPermissionsAsync(userId, hostId, $"container-{index}");
        }

        hostPermissions.GetEffectivePermissionsCalls.Should().Be(1, "主机权限与容器无关，不该逐容器查一次");
        userAssignments.ListByUserCalls.Should().Be(2, "检查器与团队上限各读一次用户分配，与容器数无关");
    }

    /// <summary>
    /// 容器列表的权限判定：总查询次数与容器数<b>无关</b>。
    /// </summary>
    [Fact]
    public async Task 容器列表的权限判定_总查询次数与容器数无关()
    {
        var withFive = await RunContainerListAsync(5);
        var withFifty = await RunContainerListAsync(50);

        withFifty.Should().Be(withFive, "容器数不该放大底层仓储的查询次数");
        withFive.Should().BeLessThanOrEqualTo(12, "一次请求内的查询次数应该是常数级");
    }

    /// <summary>
    /// 团队只授权了某个容器：别的容器没有上限（null = 不收窄）。
    /// </summary>
    [Fact]
    public async Task 团队只授权某个容器_其他容器的上限为null()
    {
        var userId = Guid.NewGuid();
        var hostId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var teamRoleId = Guid.NewGuid();

        var resolver = CreateResolver(
            [TeamRoleAssignment.Grant(Guid.NewGuid(), teamId, teamRoleId, hostId, "container-a")],
            teamRoleId,
            [Permission.ContainerRead, Permission.ContainerWrite]);

        var forA = await resolver.GetCeilingAsync(userId, hostId, "container-a");
        forA.Should().BeEquivalentTo(new[] { Permission.ContainerRead, Permission.ContainerWrite });

        var forB = await resolver.GetCeilingAsync(userId, hostId, "container-b");
        forB.Should().BeNull("没有针对该容器的团队授权时不该收窄权限");
    }

    /// <summary>
    /// 团队只做了主机级授权：主机作用域有上限，容器作用域没有。
    /// </summary>
    [Fact]
    public async Task 团队只做主机级授权_容器作用域不受约束()
    {
        var userId = Guid.NewGuid();
        var hostId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var teamRoleId = Guid.NewGuid();

        var resolver = CreateResolver(
            [TeamRoleAssignment.Grant(Guid.NewGuid(), teamId, teamRoleId, hostId)],
            teamRoleId,
            [Permission.ContainerRead, Permission.ContainerWrite]);

        var onHost = await resolver.GetCeilingAsync(userId, hostId, containerId: null);
        onHost.Should().BeEquivalentTo(new[] { Permission.ContainerRead, Permission.ContainerWrite });

        var onContainer = await resolver.GetCeilingAsync(userId, hostId, "container-a");
        onContainer.Should().BeNull("容器级作用域只认针对该容器的授权");
    }

    /// <summary>
    /// 团队只做了全局授权：全局作用域取到全局权限，主机作用域取不到。
    /// </summary>
    [Fact]
    public async Task 团队只做全局授权_全局作用域生效()
    {
        var userId = Guid.NewGuid();
        var hostId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var teamRoleId = Guid.NewGuid();

        var resolver = CreateResolver(
            [TeamRoleAssignment.Grant(Guid.NewGuid(), teamId, teamRoleId)],
            teamRoleId,
            [Permission.UserRead]);

        var globally = await resolver.GetCeilingAsync(userId, hostId: null, containerId: null);
        globally.Should().BeEquivalentTo(new[] { Permission.UserRead });

        // 全局授权在主机作用域同样「生效」，但角色里只有全局权限，
        // 主机作用域只认主机级权限 → 上限是空集（= 什么都不许），
        // 而不是 null（= 不收窄）。这是既有语义。
        var onHost = await resolver.GetCeilingAsync(userId, hostId, containerId: null);
        onHost.Should().NotBeNull();
        onHost.Should().BeEmpty();
    }

    /// <summary>
    /// 内置全局管理员不受团队上限约束，且团队仓储一次都不查。
    /// </summary>
    [Fact]
    public async Task 内置全局管理员不受团队上限约束且不查团队仓储()
    {
        var userId = Guid.NewGuid();
        var hostId = Guid.NewGuid();
        var adminRoleId = Guid.NewGuid();
        var teamRoleId = Guid.NewGuid();

        var members = new CountingTeamMemberRepository([Guid.NewGuid()]);
        var teamAssignments = new CountingTeamRoleAssignmentRepository(
        [
            TeamRoleAssignment.Grant(Guid.NewGuid(), Guid.NewGuid(), teamRoleId, hostId),
        ]);
        var roles = new CountingRoleRepository(
            [Role.CreateBuiltIn(adminRoleId, Role.AdminName)],
            teamRoleId,
            [Permission.ContainerRead]);
        var userAssignments = new CountingUserRoleAssignmentRepository(
            [UserRoleAssignment.Assign(Guid.NewGuid(), userId, adminRoleId)]);

        var resolver = new TeamPermissionResolver(
            members,
            teamAssignments,
            roles,
            userAssignments,
            NullLogger<TeamPermissionResolver>.Instance);

        var ceiling = await resolver.GetCeilingAsync(userId, hostId, "container-a");
        ceiling.Should().BeNull("内置全局管理员不受团队上限约束");

        members.ListTeamIdsByUsersCalls.Should().Be(0, "管理员短路后不必查团队");
        teamAssignments.ListByTeamsCalls.Should().Be(0, "管理员短路后不必查团队授权");
    }

    /// <summary>
    /// 团队授权的角色已被软删除：不贡献任何权限（上限为空集而非 null）。
    /// </summary>
    [Fact]
    public async Task 团队授权的角色已删除_上限为空集()
    {
        var userId = Guid.NewGuid();
        var hostId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var missingRoleId = Guid.NewGuid();

        var resolver = CreateResolver(
            [TeamRoleAssignment.Grant(Guid.NewGuid(), teamId, missingRoleId, hostId)],
            missingRoleId,
            [Permission.ContainerRead],
            teamRoleExists: false);

        var ceiling = await resolver.GetCeilingAsync(userId, hostId, containerId: null);

        // 角色查不到 → 它不贡献权限；但「团队在主机作用域有授权」这件事仍然成立，
        // 因此结果是空集（= 什么都不许），而不是 null（= 不收窄）。
        ceiling.Should().NotBeNull();
        ceiling.Should().BeEmpty();
    }

    #region 夹具

    /// <summary>
    /// 建一个团队上限解析器（桩仓储）。
    /// </summary>
    /// <param name="grants">团队授权。</param>
    /// <param name="teamRoleId">团队授权指向的角色主键。</param>
    /// <param name="teamRolePermissions">该角色的权限。</param>
    /// <param name="teamRoleExists">该角色是否真实存在（不存在 = 已软删除）。</param>
    /// <returns>解析器。</returns>
    private static TeamPermissionResolver CreateResolver(
        IReadOnlyList<TeamRoleAssignment> grants,
        Guid teamRoleId,
        IReadOnlyList<string> teamRolePermissions,
        bool teamRoleExists = true)
    {
        var roles = new List<Role> { Role.CreateBuiltIn(Guid.NewGuid(), Role.AdminName) };
        if (teamRoleExists)
        {
            roles.Add(Role.CreateBuiltIn(teamRoleId, "team-role"));
        }

        var roleRepository = new CountingRoleRepository(roles, teamRoleId, teamRolePermissions);

        return new TeamPermissionResolver(
            new CountingTeamMemberRepository(grants.Select(grant => grant.TeamId).Distinct().ToArray()),
            new CountingTeamRoleAssignmentRepository(grants),
            roleRepository,
            new CountingUserRoleAssignmentRepository([]),
            NullLogger<TeamPermissionResolver>.Instance);
    }

    /// <summary>
    /// 跑一遍「逐容器判定权限」，返回底层仓储的总查询次数。
    /// </summary>
    /// <param name="containerCount">容器数量。</param>
    /// <returns>总查询次数。</returns>
    private static async Task<int> RunContainerListAsync(int containerCount)
    {
        var userId = Guid.NewGuid();
        var hostId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var teamRoleId = Guid.NewGuid();

        var members = new CountingTeamMemberRepository([teamId]);
        var teamAssignments = new CountingTeamRoleAssignmentRepository(
        [
            TeamRoleAssignment.Grant(Guid.NewGuid(), teamId, teamRoleId, hostId),
            TeamRoleAssignment.Grant(Guid.NewGuid(), teamId, teamRoleId, hostId, "container-0"),
        ]);
        var roles = new CountingRoleRepository(
            [Role.CreateBuiltIn(Guid.NewGuid(), Role.AdminName), Role.CreateBuiltIn(teamRoleId, "team-role")],
            teamRoleId,
            [Permission.ContainerRead, Permission.ContainerWrite]);
        var userAssignments = new CountingUserRoleAssignmentRepository([]);
        var hostPermissions = new CountingPermissionChecker(
            new HashSet<string>(StringComparer.Ordinal) { Permission.ContainerRead, Permission.ContainerWrite });

        var checker = new ContainerPermissionChecker(
            hostPermissions,
            userAssignments,
            roles,
            new StubAuthorizationSettingsStore(),
            new TeamPermissionResolver(
                members,
                teamAssignments,
                roles,
                userAssignments,
                NullLogger<TeamPermissionResolver>.Instance));

        for (var index = 0; index < containerCount; index++)
        {
            await checker.GetPermissionsAsync(userId, hostId, $"container-{index}");
        }

        return members.ListTeamIdsByUsersCalls
            + teamAssignments.ListByTeamsCalls
            + userAssignments.ListByUserCalls
            + roles.FindByNameCalls
            + roles.QueryListByIdsCalls
            + roles.GetPermissionsCalls
            + hostPermissions.GetEffectivePermissionsCalls;
    }
    #endregion

    #region 桩仓储

    /// <summary>
    /// 计数的团队成员仓储。
    /// </summary>
    private sealed class CountingTeamMemberRepository : ITeamMemberRepository
    {
        private readonly IReadOnlyList<Guid> _teamIds;

        /// <summary>
        /// 初始化桩仓储。
        /// </summary>
        /// <param name="teamIds">返回的团队主键。</param>
        internal CountingTeamMemberRepository(IReadOnlyList<Guid> teamIds) => this._teamIds = teamIds;

        /// <summary>
        /// <c>ListTeamIdsByUsersAsync</c> 的调用次数。
        /// </summary>
        internal int ListTeamIdsByUsersCalls { get; private set; }

        /// <inheritdoc />
        public Task<IReadOnlyList<Guid>> ListTeamIdsByUsersAsync(
            IReadOnlyCollection<Guid> userIds,
            CancellationToken cancellationToken = default)
        {
            this.ListTeamIdsByUsersCalls++;
            return Task.FromResult(this._teamIds);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<Guid>> ListMemberIdsAsync(
            Guid teamId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> AddAsync(
            Guid teamId,
            Guid userId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> RemoveAsync(
            Guid teamId,
            Guid userId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> IsMemberAsync(
            Guid teamId,
            Guid userId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<IReadOnlyDictionary<Guid, int>> CountMembersAsync(
            IReadOnlyCollection<Guid> teamIds,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>
    /// 计数的团队角色授权仓储。
    /// </summary>
    private sealed class CountingTeamRoleAssignmentRepository : ITeamRoleAssignmentRepository
    {
        private readonly IReadOnlyList<TeamRoleAssignment> _assignments;

        /// <summary>
        /// 初始化桩仓储。
        /// </summary>
        /// <param name="assignments">返回的团队授权。</param>
        internal CountingTeamRoleAssignmentRepository(
            IReadOnlyList<TeamRoleAssignment> assignments) => this._assignments = assignments;

        /// <summary>
        /// <c>ListByTeamsAsync</c> 的调用次数。
        /// </summary>
        internal int ListByTeamsCalls { get; private set; }

        /// <inheritdoc />
        public Task<IReadOnlyList<TeamRoleAssignment>> ListByTeamsAsync(
            IReadOnlyCollection<Guid> teamIds,
            CancellationToken cancellationToken = default)
        {
            this.ListByTeamsCalls++;
            return Task.FromResult(this._assignments);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<TeamRoleAssignment>> ListByTeamAsync(
            Guid teamId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<TeamRoleAssignment?> GetAsync(
            Guid teamId,
            Guid roleId,
            Guid? hostId,
            string? containerId = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<TeamRoleAssignment?> QueryByIdAsync(
            Guid id,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<IReadOnlyList<TeamRoleAssignment>> QueryAllListAsync(
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task AddAsync(
            TeamRoleAssignment entity,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> UpdateAsync(
            TeamRoleAssignment entity,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> RemoveByIdAsync(
            Guid id,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>
    /// 计数的用户角色分配仓储。
    /// </summary>
    private sealed class CountingUserRoleAssignmentRepository : IUserRoleAssignmentRepository
    {
        private readonly IReadOnlyList<UserRoleAssignment> _assignments;

        /// <summary>
        /// 初始化桩仓储。
        /// </summary>
        /// <param name="assignments">返回的用户分配。</param>
        internal CountingUserRoleAssignmentRepository(
            IReadOnlyList<UserRoleAssignment> assignments) => this._assignments = assignments;

        /// <summary>
        /// <c>ListByUserAsync</c> 的调用次数。
        /// </summary>
        internal int ListByUserCalls { get; private set; }

        /// <inheritdoc />
        public Task<IReadOnlyList<UserRoleAssignment>> ListByUserAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            this.ListByUserCalls++;
            return Task.FromResult(this._assignments);
        }

        /// <inheritdoc />
        public Task<UserRoleAssignment?> GetAsync(
            Guid userId,
            Guid roleId,
            Guid? hostId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<IReadOnlyList<UserRoleAssignment>> ListByUsersAsync(
            IReadOnlyCollection<Guid> userIds,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<IReadOnlyList<UserRoleAssignment>> ListByHostAsync(
            Guid hostId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<int> CountByRoleIdAsync(
            Guid roleId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<int> CountGlobalByRoleAsync(
            Guid roleId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<int> CountGlobalByUserAndRoleAsync(
            Guid userId,
            Guid roleId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<UserRoleAssignment?> QueryByIdAsync(
            Guid id,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<IReadOnlyList<UserRoleAssignment>> QueryAllListAsync(
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task AddAsync(
            UserRoleAssignment entity,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> UpdateAsync(
            UserRoleAssignment entity,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> RemoveByIdAsync(
            Guid id,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>
    /// 计数的角色仓储。
    /// </summary>
    private sealed class CountingRoleRepository : IRoleRepository
    {
        private readonly IReadOnlyDictionary<Guid, Role> _roles;
        private readonly Guid _teamRoleId;
        private readonly IReadOnlyList<string> _teamRolePermissions;

        /// <summary>
        /// 初始化桩仓储。
        /// </summary>
        /// <param name="roles">存在的角色（内置 admin 必在其中）。</param>
        /// <param name="teamRoleId">团队授权指向的角色主键。</param>
        /// <param name="teamRolePermissions">该角色的权限。</param>
        internal CountingRoleRepository(
            IReadOnlyList<Role> roles,
            Guid teamRoleId,
            IReadOnlyList<string> teamRolePermissions)
        {
            this._roles = roles.ToDictionary(role => role.Id);
            this._teamRoleId = teamRoleId;
            this._teamRolePermissions = teamRolePermissions;
        }

        /// <summary>
        /// <c>FindByNameAsync</c> 的调用次数。
        /// </summary>
        internal int FindByNameCalls { get; private set; }

        /// <summary>
        /// <c>QueryListByIdsAsync</c> 的调用次数。
        /// </summary>
        internal int QueryListByIdsCalls { get; private set; }

        /// <summary>
        /// <c>GetPermissionsAsync</c> 的调用次数。
        /// </summary>
        internal int GetPermissionsCalls { get; private set; }

        /// <inheritdoc />
        public Task<Role?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
        {
            this.FindByNameCalls++;
            var role = this._roles.Values.FirstOrDefault(
                item => String.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(role);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<Role>> QueryListByIdsAsync(
            IReadOnlyCollection<Guid> ids,
            CancellationToken cancellationToken = default)
        {
            this.QueryListByIdsCalls++;
            IReadOnlyList<Role> result = ids.Where(this._roles.ContainsKey).Select(id => this._roles[id]).ToArray();
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> GetPermissionsAsync(
            Guid roleId,
            CancellationToken cancellationToken = default)
        {
            this.GetPermissionsCalls++;
            IReadOnlyList<string> permissions = roleId == this._teamRoleId ? this._teamRolePermissions : [];
            return Task.FromResult(permissions);
        }

        /// <inheritdoc />
        public Task<bool> ExistsByNameAsync(
            string name,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<Role?> GetDefaultAsync(
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> ReplacePermissionsAsync(
            Guid roleId,
            IReadOnlyList<string> permissions,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<int> CountAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> SetDefaultAsync(
            Guid id,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<Role?> QueryByIdAsync(
            Guid id,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<IReadOnlyList<Role>> QueryAllListAsync(
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task AddAsync(
            Role entity,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> UpdateAsync(
            Role entity,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> RemoveByIdAsync(
            Guid id,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>
    /// 计数的主机级权限判定桩。
    /// </summary>
    private sealed class CountingPermissionChecker : IPermissionChecker
    {
        private readonly IReadOnlySet<string> _permissions;

        /// <summary>
        /// 初始化桩。
        /// </summary>
        /// <param name="permissions">返回的有效权限集。</param>
        internal CountingPermissionChecker(IReadOnlySet<string> permissions) => this._permissions = permissions;

        /// <summary>
        /// <c>GetEffectivePermissionsAsync</c> 的调用次数。
        /// </summary>
        internal int GetEffectivePermissionsCalls { get; private set; }

        /// <inheritdoc />
        public Task<IReadOnlySet<string>> GetEffectivePermissionsAsync(
            Guid userId,
            Guid? hostId,
            CancellationToken cancellationToken = default)
        {
            this.GetEffectivePermissionsCalls++;
            return Task.FromResult(this._permissions);
        }

        /// <inheritdoc />
        public Task EnsurePermissionAsync(
            Guid userId,
            Guid? hostId,
            string permission,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> HasPermissionAsync(
            Guid userId,
            Guid? hostId,
            string permission,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<IReadOnlyList<DockerHost>> FilterVisibleHostsAsync(
            Guid userId,
            IReadOnlyList<DockerHost> hosts,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> IsAdministratorAsync(
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>
    /// 授权模式桩（固定 <c>inheritHost</c>）。
    /// </summary>
    private sealed class StubAuthorizationSettingsStore : IAuthorizationSettingsStore
    {
        /// <inheritdoc />
        public Task<string> GetModeAsync(
            CancellationToken cancellationToken = default) => Task.FromResult("inheritHost");

        /// <inheritdoc />
        public Task SetModeAsync(string mode, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
    #endregion
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Common;
using Whalefleet.Core.Permissions;
using Whalefleet.Core.Users;
using Whalefleet.IntegrationTests.Infrastructure;

using Xunit;

namespace Whalefleet.IntegrationTests.Endpoints;

/// <summary>
/// 容器查询端点（<c>/api/v1/hosts/{hostId}/containers/*</c>）的端到端测试。
/// </summary>
/// <remarks>
/// <para><b>两组用例，各证明一件事</b>：不带 <see cref="DockerFactAttribute"/> 的用例证明
/// 「主机作用域的守卫」（认证 → 主机存在 → 可见性 → 参数校验）确实生效；带它的用例证明
/// 「真实守护进程拿到的数据能被投影成对外契约」，且容器不存在时映射成 <c>1401</c> 而不是 500。</para>
/// <para><b>为什么不断言具体容器</b>：宿主机上有哪些容器不该是测试的前提——那会让用例在不同机器上
/// 时红时绿。这里只断言「形状与自洽性」（<c>total</c> 与 <c>items</c> 数量一致、分页字段回显）；
/// 需要具体容器才有意义的断言留给 0.0.10 起的创建接口用例（届时可以自己造容器）。</para>
/// </remarks>
#pragma warning disable CA1001
public class ContainerEndpointsTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private const string _password = "StrongP@ss123";
    private const string _adminName = "admin";
    private const string _operatorName = "operator";

    /// <summary>
    /// 没有任何角色分配的账号：用于验证 fail-closed。
    /// </summary>
    private const string _noRoleName = "norole";
    private const string _localHost = "local";
    private const string _unknownHost = "no-such-host";
    private const string _unknownContainer = "no-such-container-0123456789";

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly string[] _noEqualsSignEnv = ["NO_EQUALS_SIGN"];
    private static readonly string[] _sleepCommand = ["sleep", "60"];
    private static readonly string[] _shellEntrypoint = ["/bin/sh", "-c"];
    private static readonly string[] _failedCommand = ["exit 3"];

    private ApiFactory _factory = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _factory = new ApiFactory();

        using var scope = _factory.Services.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<IRoleRepository>();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var assignments = scope.ServiceProvider.GetRequiredService<IUserRoleAssignmentRepository>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();

        var adminRole = await roles.FindByNameAsync(Role.AdminName);
        var operatorRole = await roles.FindByNameAsync("operator");

        adminRole.Should().NotBeNull("内置角色应由迁移种入");
        operatorRole.Should().NotBeNull("内置角色应由迁移种入");

        var passwordHash = hasher.Hash(_password);

        await TestAccounts.CreateUserAsync(
            users,
            assignments,
            _adminName,
            passwordHash,
            adminRole);
        await TestAccounts.CreateUserAsync(
            users,
            assignments,
            _operatorName,
            passwordHash,
            operatorRole);
        await TestAccounts.CreateUserOnlyAsync(users, _noRoleName, passwordHash);
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [DockerImageFact]
    public async Task 容器角色收窄_分页过滤且写操作不能越权()
    {
        using var admin = await this.CreateAuthenticatedClientAsync(_adminName);
        var name = $"rbac-{Guid.NewGuid():N}";
        string? containerId = null;
        try
        {
            var created = await PostDataAsync<CreatedPayload>(
                admin,
                "create",
                new { image = DockerAvailability.ImageReference!, name, cmd = _sleepCommand });
            containerId = created.ContainerId;
            using var scope = _factory.Services.CreateScope();
            var user = await scope.ServiceProvider
                .GetRequiredService<IUserRepository>()
                .FindByUsernameAsync(_operatorName);
            var viewer = await scope.ServiceProvider.GetRequiredService<IRoleRepository>().FindByNameAsync("viewer");
            using var grant = await admin.PostAsJsonAsync(
                $"/api/v1/admin/users/{user!.Id}/roles/assign",
                new { host = _localHost, containerId = name, roleId = viewer!.Id });
            grant.StatusCode.Should().Be(HttpStatusCode.OK);
            var grantBody = await ReadAsync(grant);
            grantBody.GetProperty("data").GetProperty("containerId").GetString().Should().Be(containerId);
            using var operatorClient = await this.CreateAuthenticatedClientAsync(_operatorName);
            using var denied = await operatorClient.PostAsJsonAsync(
                $"/api/v1/hosts/{_localHost}/containers/start",
                new { containerId = containerId[..12] });
            denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await ReadCodeAsync(denied)).Should().Be(ErrorCodes.OperationForbidden);
            await scope.ServiceProvider
                .GetRequiredService<IAuthorizationSettingsStore>()
                .SetModeAsync("requireAssignment");
            var page = await PostDataAsync<ListPayload>(operatorClient, "list", new { all = true, pageSize = 1 });
            page.Total.Should().Be(1);
            page.Items.Should().ContainSingle().Which.Id.Should().Be(containerId);
            using var forbiddenCreate = await operatorClient.PostAsJsonAsync(
                $"/api/v1/hosts/{_localHost}/containers/create",
                new { image = DockerAvailability.ImageReference! });
            forbiddenCreate.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            using var lifetime = new CancellationTokenSource();
            var monitor = Whalefleet.Api.Realtime.ContainerPermissionMonitor.RunAsync(
                _factory.Services.GetRequiredService<IServiceScopeFactory>(), user.Id, _localHost, containerId,
                Permission.ContainerRead, lifetime);
            using var revokeLive = await admin.PostAsJsonAsync(
                $"/api/v1/admin/users/{user.Id}/roles/revoke",
                new { host = _localHost, containerId, roleId = viewer.Id });
            revokeLive.StatusCode.Should().Be(HttpStatusCode.OK);
            using var deniedInspect = await operatorClient.PostAsJsonAsync(
                $"/api/v1/hosts/{_localHost}/containers/inspect-raw", new { containerId });
            deniedInspect.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await ReadCodeAsync(deniedInspect)).Should().Be(ErrorCodes.OperationForbidden);
            await monitor.WaitAsync(TimeSpan.FromSeconds(8));
            lifetime.IsCancellationRequested.Should().BeTrue("实时通道必须在五秒复核后停止");
            using var restoreGrant = await admin.PostAsJsonAsync(
                $"/api/v1/admin/users/{user.Id}/roles/assign",
                new { host = _localHost, containerId, roleId = viewer.Id });
            restoreGrant.StatusCode.Should().Be(HttpStatusCode.OK);
            await PostOkAsync(admin, "remove", new { containerId, force = true });
            using var revoke = await admin.PostAsJsonAsync(
                $"/api/v1/admin/users/{user.Id}/roles/revoke",
                new { host = _localHost, containerId, roleId = viewer.Id });
            revoke.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            if (containerId is not null)
            {
                using var cleanup = await admin.PostAsJsonAsync(
                    $"/api/v1/hosts/{_localHost}/containers/remove",
                    new { containerId, force = true });
            }
        }
    }

    [Fact]
    public async Task 未认证_返回401()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/containers/list", content: null);

        // 未认证必须在可见性校验之前被拦下：授权中间件跑在 CurrentHostMiddleware 之前，
        // 因此这里得到的是 401 而不是「UserId 为空 → 当作非管理员」的 403。
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task 未知主机_返回1300()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_unknownHost}/containers/list",
            new { all = true });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.HostNotFound);
    }

    [Fact]
    public async Task 无任何角色分配访问主机_返回1501()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_noRoleName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/list",
            new { all = true });

        // 0.1.0 之前是 fail-closed：除管理员外一律拒绝，而不是默认放行。
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.HostForbidden);
    }

    [Fact]
    public async Task 详情_容器标识为空_返回1000()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/inspect",
            new { containerId = "  " });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task 原始详情_拒绝无效容器标识()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);
        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/inspect-raw",
            new { containerId = "../info" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [DockerImageFact]
    public async Task 原始详情_返回Docker对象及禁止缓存()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);
        var name = $"inspect-{Guid.NewGuid():N}";
        var created = await PostDataAsync<CreatedPayload>(client, "create",
            new { image = DockerAvailability.ImageReference!, name, cmd = _sleepCommand });
        try
        {
            using var response = await client.PostAsJsonAsync(
                $"/api/v1/hosts/{_localHost}/containers/inspect-raw", new { containerId = name });
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            var json = await ReadAsync(response);
            json.GetProperty("Id").GetString().Should().Be(created.ContainerId);
            json.GetProperty("Name").GetString().Should().Be($"/{name}");
            json.GetProperty("Config").GetProperty("Image").GetString().Should().NotBeNullOrEmpty();
            json.TryGetProperty("data", out _).Should().BeFalse();
        }
        finally
        {
            await PostOkAsync(client, "remove", new { containerId = created.ContainerId, force = true });
        }

        using var missing = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/inspect-raw", new { containerId = created.ContainerId });
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadCodeAsync(missing)).Should().Be(ErrorCodes.DockerResourceNotFound);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10001)]
    public async Task 日志_tail越界_返回1000(int tail)
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/logs",
            new { containerId = "anything", tail });

        // 越界是报错而不是悄悄夹紧：调用方要 100 万行却只拿到 1 万行，会以为「日志就这么多」。
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [DockerFact]
    public async Task 列表_字段回显且分页自洽()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/list",
            new { all = true, pageIndex = 0, pageSize = 5 });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var list = await ReadDataAsync<ListPayload>(response);

        list.PageIndex.Should().Be(0);
        list.PageSize.Should().Be(5);
        list.Total.Should().BeGreaterThanOrEqualTo(list.Items.Count);
        list.Items.Count.Should().BeLessThanOrEqualTo(5);

        foreach (var item in list.Items)
        {
            item.Id.Should().NotBeNullOrWhiteSpace();
            item.Name.Should().NotStartWith("/", "对外契约里的名字不带 Docker 内部的前导斜杠");
            item.Image.Should().NotBeNullOrWhiteSpace();
        }
    }

    [DockerFact]
    public async Task 列表_每页条数超上限会被夹紧()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/list",
            new { pageIndex = 0, pageSize = 5000 });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        // 夹紧后的实际值必须回显：调用方传 5000 时能看出服务端用了 100。
        (await ReadDataAsync<ListPayload>(response)).PageSize.Should().Be(100);
    }

    [DockerFact]
    public async Task 列表_含已停止时总数不小于仅运行()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        var all = await ListAsync(client, all: true);
        var runningOnly = await ListAsync(client, all: false);

        // 默认只列运行中的（与 docker ps 一致）；all=true 是 docker ps -a。
        all.Total.Should().BeGreaterThanOrEqualTo(runningOnly.Total);
    }

    [DockerImageFact]
    public async Task 列表_状态筛选_仅未运行不含运行中的容器()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);
        var name = $"wf-stopped-{Guid.NewGuid():N}";
        var stopped = await PostDataAsync<CreatedPayload>(client, "create",
            new { image = DockerAvailability.ImageReference!, name });
        string? runningId = null;
        try
        {
            var running = await PostDataAsync<CreatedPayload>(client, "create",
                new { image = DockerAvailability.ImageReference!, name = $"{name}-running", cmd = _sleepCommand });
            runningId = running.ContainerId;
            await PostOkAsync(client, "start", new { containerId = runningId });

            var result = await PostDataAsync<ListPayload>(client, "list",
                new { all = true, state = "stopped", search = name });

            result.Items.Should().ContainSingle().Which.Id.Should().Be(stopped.ContainerId);
        }
        finally
        {
            if (runningId is not null)
                await PostOkAsync(client, "remove", new { containerId = runningId, force = true });
            await PostOkAsync(client, "remove", new { containerId = stopped.ContainerId, force = true });
        }
    }

    [DockerFact]
    public async Task 列表_状态筛选_仅运行中不含已退出的容器()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/list",
            new { all = true, state = "running", pageSize = 100 });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var list = await ReadDataAsync<ListPayload>(response);

        list.Items.Should().OnlyContain(item =>
            item.State == "running" || item.State == "paused" || item.State == "restarting");
    }

    [DockerFact]
    public async Task 列表_分面计数_四档互斥且可加()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/list",
            new { all = true, pageSize = 100 });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var list = await ReadDataAsync<ListWithCountsPayload>(response);

        // 计数是「全量口径」：在「全部」档下它与 total（命中数）相等
        list.Counts.All.Should().Be(list.Total);

        // 四档必须互斥可加——界面上它们是并排的四个筛选项，
        // 加不到一起会被读成「界面算错了」。
        (list.Counts.Running + list.Counts.Stopped + list.Counts.Failed).Should().Be(list.Counts.All);
    }

    [DockerFact]
    public async Task 列表_分面计数_不受状态筛选影响()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/list",
            new { all = true, state = "running", pageSize = 100 });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var list = await ReadDataAsync<ListWithCountsPayload>(response);

        // 当前选中的是「运行中」这一档，但计数仍是全量口径：
        // 否则用户点一下「运行中」，另外三个数字全变成 0，筛选条失去对照意义。
        list.Counts.All.Should().BeGreaterThanOrEqualTo(list.Total);
        (list.Counts.Running + list.Counts.Stopped + list.Counts.Failed).Should().Be(list.Counts.All);
    }

    [DockerFact]
    public async Task 列表_按项目计数_各项目总数加起来等于全部()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/list",
            new { all = true, pageSize = 100 });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var list = await ReadDataAsync<ListWithCountsPayload>(response);

        list.Counts.ByProject.Should().NotBeNull("列表接口必须给出按项目维度的计数");

        // 组摘要与顶部筛选条是同一批数字的两种切法，加不到一起会被读成「界面算错了」
        list.Counts.ByProject!.Values.Sum(count => count.Total).Should().Be(list.Counts.All);
        list.Counts.ByProject.Values.Sum(count => count.Running).Should().Be(list.Counts.Running);
    }

    [DockerFact]
    public async Task 列表_按项目计数_不受状态筛选影响()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/list",
            new { all = true, state = "running", pageSize = 100 });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var list = await ReadDataAsync<ListWithCountsPayload>(response);

        // 组摘要回答的是「这个项目整体」，因此它的总数不能随状态筛选档跳变——
        // 否则用户点一下「运行中」，所有项目的容器数都缩成运行中那部分。
        list.Counts.ByProject.Should().NotBeNull();
        list.Counts.ByProject!.Values.Sum(count => count.Total).Should().Be(list.Counts.All);
    }

    [DockerShellImageFact]
    public async Task 列表_状态筛选_非零退出归入已停止()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        // 造一个「非零退出」的容器：命令立刻以退出码 3 结束
        var name = $"wf-failed-{Guid.NewGuid():N}";

        using var create = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/create",
            new
            {
                image = DockerAvailability.ShellImageReference!,
                name,
                entrypoint = _shellEntrypoint,
                cmd = _failedCommand,
            });

        create.StatusCode.Should().Be(HttpStatusCode.OK);

        var created = await ReadDataAsync<CreatedPayload>(create);

        try
        {
            await PostOkAsync(client, "start", new { containerId = created.ContainerId });

            // 用 inspect 确认测试夹具已经退出，再单独验证列表契约。
            ContainerStatePayload? state = null;
            for (var attempt = 0; attempt < 30; attempt++)
            {
                var detail = await PostDataAsync<ContainerExitPayload>(client, "inspect",
                    new { containerId = created.ContainerId });
                state = detail.State;
                if (state.Status == "exited")
                {
                    break;
                }

                await Task.Delay(200);
            }

            state.Should().Be(new ContainerStatePayload("exited", 3));

            using var response = await client.PostAsJsonAsync(
                $"/api/v1/hosts/{_localHost}/containers/list",
                new { all = true, state = "failed", search = name });

            response.StatusCode.Should().Be(HttpStatusCode.OK);

            var list = await ReadDataAsync<ListWithCountsPayload>(response);

            list.Items.Should().BeEmpty();
            list.Counts.Failed.Should().Be(0);
            list.Counts.Stopped.Should().Be(1);

            var stopped = await PostDataAsync<ListWithCountsPayload>(client, "list",
                new { all = true, state = "stopped", search = name });
            stopped.Items.Should().ContainSingle(i => i.Id == created.ContainerId && i.ExitCode == 3);
        }
        finally
        {
            using var cleanup = await client.PostAsJsonAsync(
                $"/api/v1/hosts/{_localHost}/containers/remove",
                new { containerId = created.ContainerId, force = true });
        }
    }

    [DockerFact]
    public async Task 列表_搜索_不可能命中的关键字总数为零()    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/list",
            new { all = true, search = "zzz-绝不可能命中的关键字-zzz" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var list = await ReadDataAsync<ListPayload>(response);

        list.Total.Should().Be(0);
        list.Items.Should().BeEmpty();
    }

    [DockerImageFact]
    public async Task 列表_搜索_按容器名命中刚创建的容器()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        var name = $"dl-search-{Guid.NewGuid():N}"[..16];
        string? containerId = null;

        try
        {
            using var created = await client.PostAsJsonAsync(
                $"/api/v1/hosts/{_localHost}/containers/create",
                new { image = DockerAvailability.ImageReference, name, cmd = _sleepCommand });

            created.StatusCode.Should().Be(HttpStatusCode.OK);

            containerId = (await ReadDataAsync<CreatedPayload>(created)).ContainerId;

            using var response = await client.PostAsJsonAsync(
                $"/api/v1/hosts/{_localHost}/containers/list",
                new { all = true, search = name });

            response.StatusCode.Should().Be(HttpStatusCode.OK);

            var list = await ReadDataAsync<ListPayload>(response);

            list.Total.Should().Be(1);
            list.Items.Should().ContainSingle().Which.Name.Should().Be(name);
        }
        finally
        {
            if (!String.IsNullOrWhiteSpace(containerId))
            {
                using var removed = await client.PostAsJsonAsync(
                    $"/api/v1/hosts/{_localHost}/containers/remove",
                    new { containerId, force = true });
            }
        }
    }

    [DockerFact]
    public async Task 列表_端口按容器端口升序()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/list",
            new { all = true, pageSize = 100 });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var list = await ReadDataAsync<ListWithPortsPayload>(response);

        // 守护进程返回的端口顺序是随机的（Go 的 map 迭代），
        // 服务端必须显式排序——否则界面上的端口行会随刷新来回跳。
        foreach (var item in list.Items)
        {
            item.Ports.Should().BeInAscendingOrder(port => port.PrivatePort);
        }
    }

    [DockerFact]
    public async Task 详情_容器不存在_返回1401()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/inspect",
            new { containerId = _unknownContainer });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.DockerResourceNotFound);
    }

    [DockerFact]
    public async Task 日志_容器不存在_返回1401()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/logs",
            new { containerId = _unknownContainer, tail = 10 });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.DockerResourceNotFound);
    }

    private static async Task<ListPayload> ListAsync(HttpClient client, bool all)
    {
        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/list",
            new { all });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        return await ReadDataAsync<ListPayload>(response);
    }

    [Fact]
    public async Task 创建_镜像为空_返回1000()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/create",
            new { image = "  " });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task 创建_重启策略非法_返回1000()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/create",
            new { image = "nginx:latest", restartPolicy = "sometimes" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task 创建_环境变量缺少等号_返回1000()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        // 不带等号的环境变量在守护进程侧只会得到一句「invalid parameter」，
        // 因此由服务端提前拒掉并指出到底是哪一项。
        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/create",
            new { image = "nginx:latest", env = _noEqualsSignEnv });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task 创建_容器端口越界_返回1000()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/create",
            new { image = "nginx:latest", ports = new[] { new { containerPort = 70000 } } });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task 创建_容器名非法_返回1000()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/create",
            new { image = "nginx:latest", name = "-不能以横杠开头" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(301)]
    public async Task 停止_waitSeconds越界_返回1000(int waitSeconds)
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/stop",
            new { containerId = "anything", waitSeconds });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [Theory]
    [InlineData("start")]
    [InlineData("stop")]
    [InlineData("restart")]
    [InlineData("remove")]
    [InlineData("kill")]
    [InlineData("pause")]
    [InlineData("resume")]
    public async Task 变更_容器标识为空_返回1000(string action)
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/{action}",
            new { containerId = " " });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [Theory]
    [InlineData("SIG KILL")]
    [InlineData("SIG\tKILL")]
    public async Task 终止_信号非法_返回1000(string signal)
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/kill",
            new { containerId = "anything", signal });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [DockerFact]
    public async Task 终止_信号为空白_按未指定处理()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/kill",
            new { containerId = _unknownContainer, signal = "   " });

        // 空白信号 = 「没填」，与省略同义：因此这里报的是「容器不存在」而不是「参数非法」。
        // 空输入框提交上来就是这个形态，把它当成错误只会让用户改一个已经对的东西。
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.DockerResourceNotFound);
    }

    [Fact]
    public async Task 变更_未知主机_返回1300()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_unknownHost}/containers/start",
            new { containerId = "anything" });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.HostNotFound);
    }

    [Fact]
    public async Task 变更_无任何角色分配_返回1501()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_noRoleName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/start",
            new { containerId = "anything" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.HostForbidden);
    }

    [DockerFact]
    public async Task 创建_镜像不存在_返回1401()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/create",
            new { image = "no-such-image-0123456789:latest" });

        // 守护进程用 404 表示「镜像不在本地」，映射成 1401 而不是 500：
        // 「镜像没拉过」是可预期状态，不该看起来像服务端故障。
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.DockerResourceNotFound);
    }

    [DockerTheory]
    [InlineData("start")]
    [InlineData("stop")]
    [InlineData("restart")]
    [InlineData("remove")]
    [InlineData("kill")]
    [InlineData("pause")]
    [InlineData("resume")]
    public async Task 变更_容器不存在_返回1401(string action)
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/{action}",
            new { containerId = _unknownContainer, force = false });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.DockerResourceNotFound);
    }

    [DockerImageFact]
    public async Task 生命周期_创建启动停止删除()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        var image = DockerAvailability.ImageReference!;
        var name = $"dm-test-{Guid.NewGuid():N}"[..16];
        string? containerId = null;

        try
        {
            // 创建：只创建不启动，因此此刻还看不到容器在运行。
            var created = await PostDataAsync<CreatedPayload>(
                client,
                "create",
                new { image, name, cmd = _sleepCommand });

            containerId = created.ContainerId;
            containerId.Should().NotBeNullOrWhiteSpace();

            // 启动 → 再启动一次：守护进程第二次返回 304，接口按成功处理（幂等），
            // 否则前端重复点一下按钮就会看到 500。
            await PostOkAsync(client, "start", new { containerId });
            await PostOkAsync(client, "start", new { containerId });

            // 详情能读到，且名字就是创建时指定的那个。
            var detail = await PostDataAsync<DetailPayload>(
                client,
                "inspect",
                new { containerId });

            detail.Id.Should().Be(containerId);
            detail.Name.Should().Be(name);

            // 日志：容器跑过，接口必然可读（内容可能为空，因此只断言形状）。
            var logs = await PostDataAsync<LogsPayload>(client, "logs", new { containerId, tail = 10 });
            logs.ContainerId.Should().Be(containerId);
            // 容器可能一行都没输出（命令是 sleep），因此这里只断言「序号递增」，
            // 不断言「有行」——后者不是本用例的考点。
            logs.Lines.Select(item => item.Seq).Should().BeInAscendingOrder();

            // 停止 → 再停一次（同样幂等）。
            await PostOkAsync(client, "stop", new { containerId, waitSeconds = 1 });
            await PostOkAsync(client, "stop", new { containerId, waitSeconds = 1 });

            // 已停止的容器可以不带 force 删除。
            await PostOkAsync(client, "remove", new { containerId });

            // 删除后详情应当如实变成 1401（而不是继续返回上一次的快照）。
            using var gone = await client.PostAsJsonAsync(
                $"/api/v1/hosts/{_localHost}/containers/inspect",
                new { containerId });

            gone.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await ReadCodeAsync(gone)).Should().Be(ErrorCodes.DockerResourceNotFound);
        }
        finally
        {
            // 兜底清理：用例中途失败也会留下容器，而「测试留下的垃圾」会让下一次跑得更糟。
            if (containerId is not null)
            {
                using var cleanup = await client.PostAsJsonAsync(
                    $"/api/v1/hosts/{_localHost}/containers/remove",
                    new { containerId, force = true });

                // 已被正常删除时这里是 404，属于预期；不断言状态码。
            }
        }
    }

    private static async Task PostOkAsync(HttpClient client, string action, object body)
    {
        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/{action}",
            body);

        response.StatusCode.Should().Be(HttpStatusCode.OK, $"“{action}” 应当成功");
    }

    private static async Task<T> PostDataAsync<T>(HttpClient client, string action, object body)
    {
        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/{action}",
            body);

        response.StatusCode.Should().Be(HttpStatusCode.OK, $"“{action}” 应当成功");

        return await ReadDataAsync<T>(response);
    }

    private async Task<HttpClient> CreateAuthenticatedClientAsync(string username)
    {
        var client = _factory.CreateClient();

        using var login = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { username, password = _password });

        login.StatusCode.Should().Be(HttpStatusCode.OK);

        var data = await ReadDataAsync<LoginPayload>(login);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", data.AccessToken);

        return client;
    }

    private static async Task<T> ReadDataAsync<T>(HttpResponseMessage response)
    {
        var body = await ReadAsync(response);

        body.GetProperty("success").GetBoolean().Should().BeTrue();

        return body.GetProperty("data").Deserialize<T>(_jsonOptions)!;
    }

    private static async Task<int> ReadCodeAsync(HttpResponseMessage response) =>
        (await ReadAsync(response)).GetProperty("code").GetInt32();

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();

        return JsonElement.Parse(json);
    }

    /// <summary>
    /// 容器列表响应的投影（只取断言用得到的字段）。
    /// </summary>
    /// <remarks>
    /// 属性名是 PascalCase 而线上是 camelCase，靠 <see cref="_jsonOptions"/> 的大小写不敏感兜住。
    /// </remarks>
    private sealed record ListPayload(List<ContainerPayload> Items, int Total, int PageIndex, int PageSize);

    /// <summary>
    /// 带分面计数的容器列表投影（用于断言界面上的四个状态筛选项）。
    /// </summary>
    private sealed record ListWithCountsPayload(
        List<ContainerWithFacetsPayload> Items,
        int Total,
        int PageIndex,
        int PageSize,
        CountsPayload Counts);

    /// <summary>
    /// 带退出码与 Compose 归属的容器列表项。
    /// </summary>
    private sealed record ContainerWithFacetsPayload(
        string Id,
        string Name,
        string Image,
        string State,
        string Status,
        int? ExitCode,
        string? ComposeProject,
        string? ComposeService);

    /// <summary>
    /// 四个状态桶的计数。
    /// </summary>
    /// <param name="All">全部数量。</param>
    /// <param name="Running">运行中数量。</param>
    /// <param name="Stopped">已停止数量。</param>
    /// <param name="Failed">失败数量。</param>
    /// <param name="ByProject">
    /// 按 Compose 项目统计的计数；键为项目名（空串 = 不属于任何 Compose 项目）。
    /// </param>
    private sealed record CountsPayload(
        int All,
        int Running,
        int Stopped,
        int Failed,
        Dictionary<string, ProjectCountsPayload>? ByProject);

    /// <summary>
    /// 单个 Compose 项目的容器计数。
    /// </summary>
    private sealed record ProjectCountsPayload(int Total, int Running);

    /// <summary>
    /// 带端口的容器列表投影（用于断言端口顺序）。
    /// </summary>
    private sealed record ListWithPortsPayload(
        List<ContainerWithPortsPayload> Items,
        int Total,
        int PageIndex,
        int PageSize);

    /// <summary>
    /// 带端口的容器列表项。
    /// </summary>
    private sealed record ContainerWithPortsPayload(
        string Id,
        string Name,
        string Image,
        string State,
        string Status,
        List<PortPayload> Ports);

    /// <summary>
    /// 端口映射项。
    /// </summary>
    private sealed record PortPayload(int PrivatePort, int? PublicPort, string Type, string? Ip);

    private sealed record ContainerPayload(string Id, string Name, string Image, string State, string Status);

    private sealed record CreatedPayload(string ContainerId, List<string> Warnings);

    private sealed record ContainerExitPayload(ContainerStatePayload State);

    private sealed record ContainerStatePayload(string Status, long? ExitCode);

    private sealed record DetailPayload(string Id, string Name, string Image);

    /// <summary>
    /// 日志响应（0.5.0 起是结构化行，不再是一整段 content）。
    /// </summary>
    /// <param name="ContainerId">容器标识。</param>
    /// <param name="Lines">日志行。</param>
    /// <param name="Truncated">是否可能还有更早的日志。</param>
    private sealed record LogsPayload(
        string ContainerId,
        IReadOnlyList<LogLinePayload> Lines,
        bool Truncated);

    /// <summary>
    /// 单条日志行。
    /// </summary>
    /// <param name="Seq">序号。</param>
    /// <param name="Timestamp">时间戳。</param>
    /// <param name="Line">正文。</param>
    private sealed record LogLinePayload(int Seq, string? Timestamp, string Line);

    private sealed record LoginPayload(string AccessToken);
}

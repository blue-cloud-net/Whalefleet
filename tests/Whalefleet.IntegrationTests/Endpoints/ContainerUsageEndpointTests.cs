using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Common;
using Whalefleet.Application.Containers;
using Whalefleet.Core.Permissions;
using Whalefleet.Core.Users;
using Whalefleet.IntegrationTests.Infrastructure;

using Xunit;

namespace Whalefleet.IntegrationTests.Endpoints;

/// <summary>
/// 容器占用聚合端点（<c>/api/v1/hosts/{hostId}/containers/usage</c>）的端到端测试。
/// </summary>
/// <remarks>
/// <para><b>三组用例，各证明一件事</b>：不带 <see cref="DockerFactAttribute"/> 的用例证明
/// 「主机作用域的守卫」（认证 → 主机存在 → 可见性）确实生效；带它的用例证明
/// 「真实守护进程上的容器能被聚合成占用快照」，且快照的三个计数**互相自洽**。</para>
/// <para><b>为什么不断言具体容器</b>：宿主机上有哪些容器不该是测试的前提。
/// 这里断言的是「形状与自洽性」——<c>sampledCount</c> 等于实际条目数、
/// <c>sampledCount ≤ runningCount</c>、<c>truncated</c> 恰好等价于「可见运行中容器数超过每主机采样上限」。</para>
/// <para><b>为什么不复用容器列表的断言</b>：占用页多了一条**采样覆盖率**的语义——
/// 采样数少于可见容器数时必须如实标注，否则界面会把「采样了 N 个」说成「全机 N 个」。</para>
/// </remarks>
#pragma warning disable CA1001
public class ContainerUsageEndpointTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private const string _password = "StrongP@ss123";
    private const string _adminName = "admin";
    private const string _operatorName = "operator";
    private const string _noRoleName = "norole";
    private const string _localHost = "local";
    private const string _unknownHost = "no-such-host";

    /// <summary>
    /// 确定不存在的容器标识。
    /// </summary>
    private static readonly string[] _missingContainerIds = ["no-such-container-id-zzz"];

    /// <summary>
    /// 反序列化响应体用的选项（缓存复用，避免每次序列化都新建）。
    /// </summary>
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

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

        await TestAccounts.CreateUserAsync(users, assignments, _adminName, passwordHash, adminRole);
        await TestAccounts.CreateUserAsync(users, assignments, _operatorName, passwordHash, operatorRole);
        await TestAccounts.CreateUserOnlyAsync(users, _noRoleName, passwordHash);
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task 未认证访问_返回401()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/containers/usage", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task 未知主机_返回1300()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_unknownHost}/containers/usage", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.HostNotFound);
    }

    [Fact]
    public async Task 无任何角色分配访问主机_返回1501()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_noRoleName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/containers/usage", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.HostForbidden);
    }

    /// <summary>
    /// 不带请求体调用**不能**被判成 400。
    /// </summary>
    /// <returns>异步任务。</returns>
    /// <remarks>
    /// <para>这个端点历史上就是「无 Body 的 POST」，既有调用方（脚本、监控、旧版前端）都在用它。
    /// 加上筛选能力之后，带请求体的绑定方式很容易把「没有请求体」变成 400——
    /// 而 400 在调用方看来就是「这个接口坏了」。</para>
    /// <para>因此这里只断言「不是 400」：有 Docker 时是 200，没有 Docker 时是 502，
    /// 两者都说明<b>请求本身被正确接收了</b>。</para>
    /// </remarks>
    [Fact]
    public async Task 不带请求体调用_不会因缺少请求体而400()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/containers/usage", content: null);

        response.StatusCode.Should().NotBe(HttpStatusCode.BadRequest, "缺少请求体不是客户端错误");
    }

    /// <summary>
    /// 请求体不是 JSON 时**不能**被判成 400。
    /// </summary>
    /// <returns>异步任务。</returns>
    /// <remarks>
    /// 这个端点从来没有请求体契约 ⇒ 历史上任何请求体都会被忽略。
    /// 加上筛选能力后若开始校验请求体，一批正常调用会突然失败。
    /// </remarks>
    [Fact]
    public async Task 请求体不是JSON_不会被判成400()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var content = new StringContent("not-json", System.Text.Encoding.UTF8, "text/plain");
        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/containers/usage", content);

        response.StatusCode.Should().NotBe(HttpStatusCode.BadRequest, "请求体不是这个端点的契约，不该因此报错");
    }

    [DockerFact]
    public async Task 本机占用快照_三个计数互相自洽()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/containers/usage", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var usage = await ReadDataAsync<UsagePayload>(response);

        usage.Containers.Should().NotBeNull();
        usage.SampledCount.Should().Be(usage.Containers.Count, "采样数就是实际有条目的容器数——订阅失败的容器不计入");
        usage.SampledCount.Should().BeLessThanOrEqualTo(usage.RunningCount, "采样数不可能超过可见的运行中容器数");
        usage.Truncated.Should().Be(
            usage.RunningCount > UsageOptions.DefaultMaxContainersPerHost,
            "截断只表示「被每主机采样上限挤掉了」；订阅失败是覆盖率不足，不是截断");
        usage.MatchedRunningCount.Should().Be(usage.RunningCount, "不带筛选时匹配数就是可见运行中容器数");
        usage.History.Should().NotBeNull("历史字段恒在（没有请求历史时是空数组），前端不必区分「没有」与「空」");
        usage.History.Should().BeEmpty("没请求历史就不该返回历史");
    }

    [DockerFact]
    public async Task 本机占用快照_条目字段齐全且值可空()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/containers/usage", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var usage = await ReadDataAsync<UsagePayload>(response);

        foreach (var entry in usage.Containers)
        {
            entry.ContainerId.Should().NotBeNullOrWhiteSpace();
            entry.ContainerName.Should().NotBeNullOrWhiteSpace();
            entry.Image.Should().NotBeNullOrWhiteSpace();
            entry.State.Should().NotBeNullOrWhiteSpace();

            // 值允许为空（首帧未到 ⇒「采集中」），但内存上限是「未设限 = 0」而不是 null。
            if (entry.MemoryLimit is null)
            {
                entry.MemoryUsage.Should().BeNull("没有内存上限时，占用量也不该凭空出现");
            }
            else
            {
                entry.MemoryLimit.Should().BeGreaterThanOrEqualTo(0);
            }
        }
    }

    [DockerFact]
    public async Task 带筛选条件的请求_只返回匹配项且匹配数自洽()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/usage",
            new { search = "no-such-container-name-zzz" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var usage = await ReadDataAsync<UsagePayload>(response);

        usage.Containers.Should().BeEmpty("没有匹配就是没有匹配");
        usage.MatchedRunningCount.Should().Be(0, "匹配数必须为 0，界面据此区分「无匹配」与「采样未覆盖」");
        usage.RunningCount.Should().BeGreaterThanOrEqualTo(0);
        usage.SampledCount.Should().BeLessThanOrEqualTo(usage.RunningCount);
    }

    [DockerFact]
    public async Task 请求历史的容器_只返回当前结果内的容器()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/usage",
            new { historyContainerIds = _missingContainerIds });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var usage = await ReadDataAsync<UsagePayload>(response);

        usage.History.Should().BeEmpty("不在当前结果里的容器不给历史——授权与筛选不能因为换个字段读历史而漏掉");
    }

    [DockerFact]
    public async Task 请求当前结果内的容器历史_返回该容器的历史条目()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var snapshot = await client.PostAsync($"/api/v1/hosts/{_localHost}/containers/usage", content: null);
        snapshot.StatusCode.Should().Be(HttpStatusCode.OK);
        var usage = await ReadDataAsync<UsagePayload>(snapshot);

        // 用索引器而不是 FirstOrDefault：容器列表是可索引集合（CA1826），
        // 空列表时同样要「没有可验证的对象 ⇒ 不算失败」。
        var first = usage.Containers.Count > 0 ? usage.Containers[0] : null;
        if (first is null)
        {
            // 这台机器上没有运行中的容器 ⇒ 没有可验证的对象，不算失败
            return;
        }

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/hosts/{_localHost}/containers/usage",
            new { historyContainerIds = new[] { first.ContainerId } });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var withHistory = await ReadDataAsync<UsagePayload>(response);

        var history = withHistory.History.Should().ContainSingle().Subject;
        history.ContainerId.Should().Be(first.ContainerId);
        history.Samples.Should().NotBeNull();
    }

    /// <summary>
    /// 造一个带令牌的客户端。
    /// </summary>
    /// <param name="username">用户名。</param>
    /// <returns>已认证的客户端。</returns>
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

    /// <summary>
    /// 读取响应中的错误码。
    /// </summary>
    /// <param name="response">响应。</param>
    /// <returns>错误码。</returns>
    private static async Task<int> ReadCodeAsync(HttpResponseMessage response) =>
        (await ReadAsync(response)).GetProperty("code").GetInt32();

    /// <summary>
    /// 读取响应中的 data。
    /// </summary>
    /// <typeparam name="T">数据类型。</typeparam>
    /// <param name="response">响应。</param>
    /// <returns>data 部分。</returns>
    private static async Task<T> ReadDataAsync<T>(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        var root = JsonElement.Parse(json);

        return root.GetProperty("data").Deserialize<T>(_jsonOptions)!;
    }

    /// <summary>
    /// 读取响应根节点。
    /// </summary>
    /// <param name="response">响应。</param>
    /// <returns>根节点。</returns>
    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();

        return JsonElement.Parse(json);
    }

    /// <summary>
    /// 占用快照。
    /// </summary>
    /// <param name="Containers">容器条目。</param>
    /// <param name="SampledCount">采样数。</param>
    /// <param name="RunningCount">可见运行中容器数。</param>
    /// <param name="MatchedRunningCount">命中筛选的可见运行中容器数。</param>
    /// <param name="Truncated">是否被截断。</param>
    /// <param name="History">短时历史。</param>
    private sealed record UsagePayload(
        IReadOnlyList<UsageEntryPayload> Containers,
        int SampledCount,
        int RunningCount,
        int MatchedRunningCount,
        bool Truncated,
        IReadOnlyList<UsageHistoryPayload> History);

    /// <summary>
    /// 单个容器的占用条目。
    /// </summary>
    /// <param name="ContainerId">容器标识。</param>
    /// <param name="ContainerName">容器名。</param>
    /// <param name="Image">镜像名。</param>
    /// <param name="State">状态。</param>
    /// <param name="CpuPercent">CPU 百分比。</param>
    /// <param name="MemoryUsage">内存占用。</param>
    /// <param name="MemoryLimit">内存上限。</param>
    /// <param name="NetworkRxBytesPerSecond">接收速率。</param>
    /// <param name="NetworkTxBytesPerSecond">发送速率。</param>
    /// <param name="SampleTimestamp">采样时刻。</param>
    private sealed record UsageEntryPayload(
        string ContainerId,
        string ContainerName,
        string Image,
        string State,
        double? CpuPercent,
        long? MemoryUsage,
        long? MemoryLimit,
        double? NetworkRxBytesPerSecond,
        double? NetworkTxBytesPerSecond,
        DateTimeOffset? SampleTimestamp);

    /// <summary>
    /// 单个容器的短时历史。
    /// </summary>
    /// <param name="ContainerId">容器标识。</param>
    /// <param name="Samples">采样点。</param>
    private sealed record UsageHistoryPayload(
        string ContainerId,
        IReadOnlyList<UsageSamplePayload> Samples);

    /// <summary>
    /// 历史里的一个采样点。
    /// </summary>
    /// <param name="Timestamp">采样时刻。</param>
    /// <param name="CpuPercent">CPU 百分比。</param>
    /// <param name="MemoryUsage">内存占用。</param>
    /// <param name="MemoryLimit">内存上限。</param>
    /// <param name="NetworkRxBytesPerSecond">接收速率。</param>
    /// <param name="NetworkTxBytesPerSecond">发送速率。</param>
    private sealed record UsageSamplePayload(
        DateTimeOffset Timestamp,
        double? CpuPercent,
        long? MemoryUsage,
        long? MemoryLimit,
        double? NetworkRxBytesPerSecond,
        double? NetworkTxBytesPerSecond);

    /// <summary>
    /// 登录响应。
    /// </summary>
    /// <param name="AccessToken">访问令牌。</param>
    private sealed record LoginPayload(string AccessToken);
}

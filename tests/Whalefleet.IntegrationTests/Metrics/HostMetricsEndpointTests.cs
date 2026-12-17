using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using Whalefleet.Agent.Transport;
using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Metrics;
using Whalefleet.Application.Common;
using Whalefleet.Core.Permissions;
using Whalefleet.Core.Users;
using Whalefleet.Infrastructure.Agents;
using Whalefleet.IntegrationTests.Infrastructure;

using Xunit;

namespace Whalefleet.IntegrationTests.Metrics;

/// <summary>
/// <c>POST /api/v1/hosts/{hostId}/metrics</c> 的端到端测试（0.19.0）。
/// </summary>
/// <remarks>
/// <para>这个端点把「某台主机的宿主机指标视图」交给前端，守护的是四件容易写错的事：
/// <b>权限</b>（走 <c>CurrentHostMiddleware</c>：未知主机 404、无权 403）、
/// <b>从未上报过的主机</b>（返回 200，但 <c>available</c> 为假且<b>不带任何指标值</b>——
/// 不能给一套全 0 的负载与内存，「不知道」不是「确实是 0」）、
/// <b>采样内容</b>（负载 / CPU / 内存字段要原样透出）、
/// 以及<b>历史序列</b>（由旧到新，且有上限，不会无限膨胀）。</para>
/// <para><b>为什么「从未上报」是 200 而不是 404</b>：主机是存在的，只是还没有指标数据。
/// 这与「主机不存在」是两件事——混成同一个错误码，会让前端把「还没上报」
/// 显示成「主机没了」。</para>
/// </remarks>
#pragma warning disable CA1001
public sealed class HostMetricsEndpointTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private const string _password = "StrongP@ss123";
    private const string _adminName = "admin";
    private const string _noRoleName = "norole";
    private const string _localHost = "local";
    private const string _unknownHost = "no-such-host";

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
        adminRole.Should().NotBeNull("内置角色应由迁移种入");

        var passwordHash = hasher.Hash(_password);

        await TestAccounts.CreateUserAsync(users, assignments, _adminName, passwordHash, adminRole);
        await TestAccounts.CreateUserOnlyAsync(users, _noRoleName, passwordHash);
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task 指标_未认证返回401()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/metrics", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task 指标_未知主机返回1300()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_unknownHost}/metrics", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.HostNotFound);
    }

    [Fact]
    public async Task 指标_无任何角色分配的用户返回1501()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_noRoleName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/metrics", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.HostForbidden);
    }

    [Fact]
    public async Task 指标_从未上报过的主机返回200且不可用()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/metrics", content: null);

        // 主机存在 ⇒ 200。指标还没到是另一件事，不该报成 404。
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var view = await ReadDataAsync<MetricsViewPayload>(response);

        // 不可采集 ⇒ available 为假，且**不带任何指标值**：
        // 给一套全 0 的负载与内存，会让调用方把「没采到」当成「这台机器是闲的」。
        view.Available.Should().BeFalse();
        view.LastSeenAt.Should().BeNull();
        view.Current.Should().BeNull();
        view.History.Should().BeEmpty();
    }

    [Fact]
    public async Task 指标_上报后返回最近一次采样()
    {
        // 写入走具体实现：IHostMetricsStore 是**只读**抽象（应用层只读，基础设施层写）。
        var store = _factory.Services.GetRequiredService<HostMetricsStore>();

        store.Record(_localHost, new HostMetricsSample(
            Cpu:
            [
                new CpuTimeSample("0", "user", 12.5),
                new CpuTimeSample("0", "idle", 900),
            ],
            Load1: 0.5,
            Load5: 0.4,
            Load15: 0.3,
            BootTimeSeconds: 1_700_000_000,
            TimeSeconds: 1_700_000_123.5,
            Memory:
            [
                new MemorySample("MemTotal_bytes", 16_000_000_000),
                new MemorySample("MemAvailable_bytes", 8_000_000_000),
            ]), HostMetricSources.AgentDirect);

        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/metrics", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var view = await ReadDataAsync<MetricsViewPayload>(response);

        view.Available.Should().BeTrue();
        view.LastSeenAt.Should().NotBeNull("平台收到过采样，就该知道数据有多旧");
        view.History.Should().HaveCount(1);

        view.Current.Should().NotBeNull();
        MetricsPayload snapshot = view.Current!;

        snapshot.Load1.Should().Be(0.5);
        snapshot.Load15.Should().Be(0.3);
        snapshot.BootTimeSeconds.Should().Be(1_700_000_000);
        snapshot.TimeSeconds.Should().Be(1_700_000_123.5);

        snapshot.Cpu.Should().HaveCount(2);
        snapshot.Cpu[0].Cpu.Should().Be("0");
        snapshot.Cpu[0].Mode.Should().Be("user");
        snapshot.Cpu[0].Seconds.Should().Be(12.5);

        snapshot.Memory.Should().HaveCount(2);
        snapshot.Memory.Should().Contain(memory => memory.Key == "MemTotal_bytes" && memory.Value == 16_000_000_000);
    }

    [Fact]
    public async Task 指标_多次上报后返回由旧到新的历史序列()
    {
        var store = _factory.Services.GetRequiredService<HostMetricsStore>();

        store.Record(_localHost, CreateSample(0.1), HostMetricSources.AgentDirect);
        store.Record(_localHost, CreateSample(0.2), HostMetricSources.AgentDirect);
        store.Record(_localHost, CreateSample(0.3), HostMetricSources.AgentDirect);

        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/metrics", content: null);

        var view = await ReadDataAsync<MetricsViewPayload>(response);

        // 历史序列必须由旧到新：反了的话前端画出来的曲线是时间倒流的。
        view.History.Should().HaveCount(3);
        view.History.Select(item => item.Load1).Should().ContainInOrder(0.1, 0.2, 0.3);
        view.Current!.Load1.Should().Be(0.3, "当前值应是最近一次采样");
    }

    [Fact]
    public async Task 指标_历史序列长度有上限()
    {
        var store = _factory.Services.GetRequiredService<HostMetricsStore>();

        // 环形缓冲只保留最近 60 条：历史是用来画曲线的，不是用来当审计日志的。
        for (int i = 1; i <= 65; i++)
        {
            store.Record(_localHost, CreateSample(i), HostMetricSources.AgentDirect);
        }

        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/metrics", content: null);

        var view = await ReadDataAsync<MetricsViewPayload>(response);

        view.History.Should().HaveCount(60);
        view.Current!.Load1.Should().Be(65, "当前值不受环形缓冲上限影响");
        view.History[0].Load1.Should().Be(6, "最老保留的是第 6 次采样");
    }

    [Fact]
    public async Task 指标_主机静默被清理后变为不可用()
    {
        var store = _factory.Services.GetRequiredService<HostMetricsStore>();

        store.Record(_localHost, CreateSample(0.5), HostMetricSources.AgentDirect);

        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using (var before = await client.PostAsync($"/api/v1/hosts/{_localHost}/metrics", content: null))
        {
            var view = await ReadDataAsync<MetricsViewPayload>(before);
            view.Available.Should().BeTrue();
        }

        // 静默超过阈值的条目会被清掉（连同它的 Prometheus 序列）。
        // 清理之后这台主机「没有指标」而不是「指标全是 0」。
        store.Prune(TimeSpan.Zero);

        using var after = await client.PostAsync($"/api/v1/hosts/{_localHost}/metrics", content: null);
        var pruned = await ReadDataAsync<MetricsViewPayload>(after);

        pruned.Available.Should().BeFalse();
        pruned.Current.Should().BeNull();
        pruned.History.Should().BeEmpty();
    }

    [Fact]
    public async Task 指标_历史序列的响应体有界()
    {
        var store = _factory.Services.GetRequiredService<HostMetricsStore>();

        // 按真实规模造：16 核 × 2 个 mode + 30 个内存字段，一次采样约 62 个数字。
        for (int i = 1; i <= 65; i++)
        {
            store.Record(_localHost, CreateLargeSample(i), HostMetricSources.AgentDirect);
        }

        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/metrics", content: null);

        string json = await response.Content.ReadAsStringAsync();

        // 60 点历史 × 每次约 62 个数字，最坏也就百 KB 量级。
        // 这个上限是为了兜住「哪天有人把 history 改成不截断」这种回归：
        // 一次查询吐几十 MB，前端直接被拖垮。
                // 实测值约 200 KB（60 点 × 62 个数字），上限给到两倍余量。
        // 这条是为了兜住「哪天有人把 history 改成不截断」这种回归：
        // 一次查询吐几十 MB，前端直接被拖垮。
        json.Length.Should().BeLessThan(400_000, "指标视图的响应体必须有界");
    }

    private static HostMetricsSample CreateSample(double load1) =>
        new(
            Cpu:
            [
                new CpuTimeSample("0", "user", 12.5),
                new CpuTimeSample("0", "idle", 900),
            ],
            Load1: load1,
            Load5: 0.4,
            Load15: 0.3,
            BootTimeSeconds: 1_700_000_000,
            TimeSeconds: 1_700_000_123.5,
            Memory:
            [
                new MemorySample("MemTotal_bytes", 16_000_000_000),
                new MemorySample("MemAvailable_bytes", 8_000_000_000),
            ]);

    private static HostMetricsSample CreateLargeSample(int index)
    {
        var cpu = new List<CpuTimeSample>();

        for (int core = 0; core < 16; core++)
        {
            cpu.Add(new CpuTimeSample(
                core.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "user",
                index * 1.5));
            cpu.Add(new CpuTimeSample(
                core.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "idle",
                index * 900));
        }

        var memory = new List<MemorySample>();

        for (int i = 0; i < 30; i++)
        {
            memory.Add(new MemorySample(
                $"MemField{i}_bytes",
                16_000_000_000d - (i * 100_000_000d)));
        }

        return new HostMetricsSample(
            Cpu: cpu,
            Load1: index,
            Load5: index,
            Load15: index,
            BootTimeSeconds: 1_700_000_000,
            TimeSeconds: 1_700_000_123.5,
            Memory: memory);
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

        // JsonElement.Parse 内部已做 Clone：元素不依赖文档的生命周期。
        return JsonElement.Parse(json);
    }

    private sealed record LoginPayload(string AccessToken);

    private sealed record MetricsViewPayload(
        bool Available,
        DateTimeOffset? LastSeenAt,
        MetricsPayload? Current,
        List<MetricsPayload> History);

    private sealed record MetricsPayload(
        double Load1,
        double Load5,
        double Load15,
        long BootTimeSeconds,
        double TimeSeconds,
        List<CpuPayload> Cpu,
        List<MemoryPayload> Memory);

    private sealed record CpuPayload(string Cpu, string Mode, double Seconds, bool Guest);

    private sealed record MemoryPayload(string Key, double Value);
}

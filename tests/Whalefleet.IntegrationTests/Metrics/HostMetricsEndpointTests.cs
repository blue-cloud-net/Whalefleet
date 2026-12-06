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
/// <para>这个端点把「某台主机的最近一次宿主机采样」交给前端，守护的是三件容易写错的事：
/// <b>权限</b>（走 <c>CurrentHostMiddleware</c>：未知主机 404、无权 403）、
/// <b>从未上报过的主机</b>（返回 200 + <c>data: null</c>）、
/// 以及<b>采样内容</b>（负载 / CPU / 内存字段要原样透出）。</para>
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
    public async Task 指标_从未上报过的主机返回200且数据为null()
    {
        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/metrics", content: null);

        // 主机存在 ⇒ 200。指标还没到是另一件事，不该报成 404。
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await ReadAsync(response);
        body.GetProperty("success").GetBoolean().Should().BeTrue();
        body.GetProperty("data").ValueKind.Should().Be(JsonValueKind.Null);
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
            ]));

        using var client = await this.CreateAuthenticatedClientAsync(_adminName);

        using var response = await client.PostAsync($"/api/v1/hosts/{_localHost}/metrics", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var snapshot = await ReadDataAsync<MetricsPayload>(response);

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
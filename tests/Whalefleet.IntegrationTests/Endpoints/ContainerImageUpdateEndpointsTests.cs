using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using Whalefleet.Application.Abstractions;
using Whalefleet.Core.Permissions;
using Whalefleet.Core.Users;
using Whalefleet.IntegrationTests.Infrastructure;

using Xunit;

namespace Whalefleet.IntegrationTests.Endpoints;

/// <summary>
/// 容器级「拉取镜像最新版并重建」端点的端到端测试（0.15.0）。
/// </summary>
/// <remarks>
/// <para><b>为什么没有「真的拉镜像并重建」的正向用例</b>：那一步要连公网拉一个真实镜像，
/// 会让用例变成「今天 Docker Hub 通不通」的检测器——断网、限流、镜像被删都会让它们变红，
/// 而它们要验的与这些毫无关系。重建内核本身（让位改名、失败回滚、授权搬移）
/// 已由 <c>ContainerMutationEndpointsTests</c> 覆盖；这里只验这个端点<b>自己</b>的契约：
/// 校验、鉴权、以及逐个容器的结果口径。</para>
/// <para><b>「摘要固定的镜像」是个必须覆盖的分支</b>：它压根没有「可更新的标签」，
/// 端点必须<b>跳过</b>而不是去拉一个必然失败的引用。</para>
/// </remarks>
// CA1001 只认 IDisposable，认不出 IAsyncLifetime.DisposeAsync；
// 而本类确实在 DisposeAsync 里释放了 ApiFactory（见下方）。
#pragma warning disable CA1001
public class ContainerImageUpdateEndpointsTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private const string _password = "StrongP@ss123";
    private const string _adminName = "admin";
    private const string _localHost = "local";
    private const string _containersEndpoint = "/api/v1/hosts/local/containers";

    /// <summary>
    /// 任意容器标识（用于「未登录」用例）。
    /// </summary>
    private static readonly string[] _anyContainerIds = ["whatever"];

    /// <summary>
    /// 确定不存在的容器标识。
    /// </summary>
    private static readonly string[] _missingContainerIds = ["不存在的容器"];

    private readonly JsonSerializerOptions _jsonOptions = new()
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

        await TestAccounts.CreateUserAsync(
            users,
            assignments,
            _adminName,
            hasher.Hash(_password),
            adminRole);
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task 更新并重建_需要登录()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            $"{_containersEndpoint}/update-image",
            new { containerIds = _anyContainerIds });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task 更新并重建_拒绝空批次()
    {
        using var client = await this.CreateAuthenticatedClientAsync();

        using var response = await client.PostAsJsonAsync(
            $"{_containersEndpoint}/update-image",
            new { containerIds = Array.Empty<string>() });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task 更新并重建_容器不存在时逐个报失败而不是整批报错()
    {
        using var client = await this.CreateAuthenticatedClientAsync();

        using var response = await client.PostAsJsonAsync(
            $"{_containersEndpoint}/update-image",
            new { containerIds = _missingContainerIds });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var results = await ReadDataAsync(response);
        var only = results.EnumerateArray().Should().ContainSingle().Which;
        only.GetProperty("containerId").GetString().Should().Be("不存在的容器");
        only.GetProperty("status").GetString().Should().Be("failed");
        // 失败必须带原因：只给一个「failed」的话，界面无从提示。
        only.GetProperty("message").ValueKind.Should().Be(JsonValueKind.String);
    }

    [DockerImageFact]
    public async Task 更新并重建_摘要固定的镜像被跳过()
    {
        using var client = await this.CreateAuthenticatedClientAsync();
        var reference = DockerAvailability.ImageReference!;

        using var imageResponse = await client.PostAsJsonAsync(
            "/api/v1/hosts/local/images/inspect", new { imageId = reference });
        imageResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var repoDigest = (await ReadDataAsync(imageResponse))
            .GetProperty("repoDigests").EnumerateArray().First().GetString()!;

        using var created = await client.PostAsJsonAsync(
            $"{_containersEndpoint}/create",
            new { image = repoDigest, name = $"update-skip-{Guid.NewGuid():N}" });
        created.StatusCode.Should().Be(HttpStatusCode.OK);
        var containerId = (await ReadDataAsync(created)).GetProperty("containerId").GetString();

        try
        {
            using var response = await client.PostAsJsonAsync(
                $"{_containersEndpoint}/update-image",
                new { containerIds = new[] { containerId } });

            response.StatusCode.Should().Be(HttpStatusCode.OK);

            var only = (await ReadDataAsync(response)).EnumerateArray().Should().ContainSingle().Which;
            only.GetProperty("status").GetString().Should().Be("skipped");
            // 跳过的容器不能被重建：新旧 ID 相同。
            only.GetProperty("newContainerId").ValueKind.Should().Be(JsonValueKind.Null);
        }
        finally
        {
            using var removed = await client.PostAsJsonAsync(
                $"{_containersEndpoint}/remove", new { containerId, force = true });
            removed.StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    /// <summary>
    /// 读取响应体里的 <c>data</c>。
    /// </summary>
    /// <param name="response">响应。</param>
    /// <returns><c>data</c> 节点。</returns>
    private static async Task<JsonElement> ReadDataAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        var json = JsonElement.Parse(text);

        return json.GetProperty("data");
    }

    /// <summary>
    /// 以 admin 身份建一个已登录客户端。
    /// </summary>
    /// <returns>已认证客户端。</returns>
    private async Task<HttpClient> CreateAuthenticatedClientAsync()
    {
        var client = _factory.CreateClient();

        using var login = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { username = _adminName, password = _password });

        login.StatusCode.Should().Be(HttpStatusCode.OK);

        var text = await login.Content.ReadAsStringAsync();
        var token = JsonElement.Parse(text)
            .GetProperty("data")
            .GetProperty("accessToken")
            .GetString();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client;
    }
}

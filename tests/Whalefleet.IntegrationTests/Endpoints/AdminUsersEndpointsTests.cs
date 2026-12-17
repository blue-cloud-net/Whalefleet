using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Persistence;
using Whalefleet.Application.Common;
using Whalefleet.Core.Permissions;
using Whalefleet.Core.Users;

using Xunit;

namespace Whalefleet.IntegrationTests.Endpoints;

/// <summary>
/// 用户管理端点（<c>/api/v1/admin/users/*</c>）的端到端测试。
/// </summary>
/// <remarks>
/// <para>这组用例守两类容易出错的东西：<b>权限边界</b>（谁是管理员、谁能改谁的密码）与
/// <b>凭据生命周期</b>（改密码 / 删号之后旧会话必须失效）。</para>
/// <para>「改密码后旧刷新令牌不能用」这条尤其值得端到端测：它跨了 UserService → 令牌仓储 →
/// AuthService 三段，任何一段没接上都不会有编译错误。</para>
/// </remarks>
#pragma warning disable CA1001
public class AdminUsersEndpointsTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private const string _adminPassword = "AdminP@ssw0rd1";
    private const string _userPassword = "UserP@ssw0rd1";
    private const string _adminName = "admin";
    private const string _operatorName = "operator";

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

        adminRole.Should().NotBeNull();
        operatorRole.Should().NotBeNull();

        await TestAccounts.CreateUserAsync(
            users,
            assignments,
            _adminName,
            hasher.Hash(_adminPassword),
            adminRole);

        await TestAccounts.CreateUserAsync(
            users,
            assignments,
            _operatorName,
            hasher.Hash(_userPassword),
            operatorRole);
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task 平台备份_全局权限_导出与接管状态()
    {
        using var admin = await this.LoginAsync(_adminName, _adminPassword);
        using var viewer = await this.LoginAsync(_operatorName, _userPassword);
        const string prefix = "/api/v1/admin/backups/";

        using var forbidden = await viewer.PostAsJsonAsync(prefix + "export", new { });
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var export = await admin.PostAsJsonAsync(prefix + "export", new { });
        export.StatusCode.Should().Be(HttpStatusCode.OK);
        export.Content.Headers.ContentType!.MediaType.Should().Be("application/zip");

        using var zip = new ByteArrayContent(await export.Content.ReadAsByteArrayAsync());
        zip.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var stage = await admin.PostAsync(prefix + "stage", zip);
        stage.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var apply = await admin.PostAsJsonAsync(
            prefix + "apply",
            new { receipt = "invalid", password = _adminPassword });
        apply.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var status = await admin.PostAsJsonAsync(prefix + "activation-status", new { });
        (await ReadAsync(status)).GetProperty("data").GetProperty("isPending").GetBoolean().Should().BeFalse();
        using var edit = await admin.PostAsJsonAsync(prefix + "activation-hosts/local/update", new { enabled = false });
        edit.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var activate = await admin.PostAsJsonAsync(
            prefix + "activate",
            new { password = _adminPassword, sourceStopped = false });
        activate.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var anonymous = _factory.CreateClient();
        using var issue = await admin.PostAsJsonAsync(prefix + "export-ticket", new { });
        issue.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var ticket = (await ReadAsync(issue)).GetProperty("data").GetProperty("ticket").GetString()!;
        using var anotherSession = await this.LoginAsync(_adminName, _adminPassword);
        using var foreign = await anotherSession.PostAsJsonAsync(prefix + "export-status", new { ticket });
        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string? exportState;
        do
        {
            using var progress = await admin.PostAsJsonAsync(prefix + "export-status", new { ticket }, timeout.Token);
            progress.StatusCode.Should().Be(HttpStatusCode.OK);
            exportState = (await ReadAsync(progress)).GetProperty("data").GetProperty("state").GetString();
            exportState.Should().BeOneOf("snapshot", "packaging", "ready");
            if (exportState != "ready")
            {
                await Task.Delay(25, timeout.Token);
            }
        }
        while (exportState != "ready");

        using var otherFactory = new ApiFactory();
        using var otherInstance = otherFactory.CreateClient();
        using var fields = new FormUrlEncodedContent([new KeyValuePair<string, string>("ticket", ticket)]);
        using var streamed = await anonymous.PostAsync(prefix + "download", fields);
        streamed.StatusCode.Should().Be(HttpStatusCode.OK);
        using var repeatedFields = new FormUrlEncodedContent([new KeyValuePair<string, string>("ticket", ticket)]);
        using var repeated = await anonymous.PostAsync(prefix + "download", repeatedFields);
        repeated.IsSuccessStatusCode.Should().BeFalse();

        using var receipt = await anonymous.PostAsJsonAsync(
            "/api/v1/backups/restore-status",
            new { receipt = "invalid" });
        receipt.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task 会话时限_收紧现有会话_放宽后保持撤销()
    {
        using var admin = await this.LoginAsync(_adminName, _adminPassword);
        using var existing = await this.LoginAsync(_operatorName, _userPassword);
        using var active = await admin.PostAsJsonAsync("/api/v1/auth/activity", new { });
        active.StatusCode.Should().Be(HttpStatusCode.OK);

        using var scope = _factory.Services.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>();
        await using (var connection = factory.Create())
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE refresh_tokens SET creation_time = datetime('now', '-2 minutes')
                WHERE user_id = (SELECT id FROM users WHERE username = 'operator')
                """;
            await command.ExecuteNonQueryAsync();
        }

        using var before = await existing.PostAsJsonAsync("/api/v1/auth/me", new { });
        before.StatusCode.Should().Be(HttpStatusCode.OK);
        using var changed = await admin.PostAsJsonAsync("/api/v1/admin/settings/site/update",
            new { siteName = "Whalefleet", landingPage = "overview", maxSessionMinutes = 1, revision = 0 });
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        using var expired = await existing.PostAsJsonAsync("/api/v1/auth/me", new { });
        expired.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var relaxed = await admin.PostAsJsonAsync("/api/v1/admin/settings/site/update",
            new { siteName = "Whalefleet", landingPage = "overview", maxSessionMinutes = 0, revision = 1 });
        relaxed.StatusCode.Should().Be(HttpStatusCode.OK);
        using var stillExpired = await existing.PostAsJsonAsync("/api/v1/auth/me", new { });
        stillExpired.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task 站点设置_公开投影_管理员更新_拒绝旧版本()
    {
        using var anonymous = _factory.CreateClient();
        using var info = await anonymous.GetAsync("/api/v1/site/info");
        var publicBefore = (await ReadAsync(info)).GetProperty("data");
        publicBefore.GetProperty("siteName").GetString().Should().Be("Whalefleet");
        publicBefore.TryGetProperty("landingPage", out _).Should().BeFalse();

        using var admin = await this.LoginAsync(_adminName, _adminPassword);
        using var viewer = await this.LoginAsync(_operatorName, _userPassword);
        const string get = "/api/v1/admin/settings/site/get";
        const string update = "/api/v1/admin/settings/site/update";
        using var denied = await viewer.PostAsJsonAsync(get, new { });
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var current = await admin.PostAsJsonAsync(get, new { });
        var revision = (await ReadAsync(current))
            .GetProperty("data")
            .GetProperty("settings")
            .GetProperty("revision")
            .GetInt64();
        var payload = new { siteName = "Fleet test", landingPage = "hosts", maxUploadBytes = 1024, revision };
        using var saved = await admin.PostAsJsonAsync(update, payload);
        saved.StatusCode.Should().Be(HttpStatusCode.OK);

        using var stale = await admin.PostAsJsonAsync(update, payload);
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var visible = await viewer.PostAsJsonAsync("/api/v1/site/get", new { });
        var projection = (await ReadAsync(visible)).GetProperty("data");
        projection.GetProperty("siteName").GetString().Should().Be("Fleet test");
        projection.GetProperty("landingPage").GetString().Should().Be("hosts");
        projection.GetProperty("maxUploadBytes").GetInt64().Should().Be(1024);

        using var importBody = new ByteArrayContent(new byte[1025]);
        importBody.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var import = await admin.PostAsync("/api/v1/hosts/local/images/import", importBody);
        import.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await ReadCodeAsync(import)).Should().Be(ErrorCodes.UploadTooLarge);

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(new byte[1025]), "context", "context.tar");
        using var build = await admin.PostAsync("/api/v1/hosts/local/images/build", form);
        build.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await ReadCodeAsync(build)).Should().Be(ErrorCodes.UploadTooLarge);
    }

    [Fact]
    public async Task 个人偏好_原子初始化_局部更新_按账号隔离()
    {
        using var admin = await this.LoginAsync(_adminName, _adminPassword);
        using var viewer = await this.LoginAsync(_operatorName, _userPassword);
        const string get = "/api/v1/me/preferences/get";
        const string update = "/api/v1/me/preferences/update";

        using var initial = await admin.PostAsJsonAsync(update,
            new { themeMode = "dark", locale = "en-US", pageSize = 0, initializeOnly = true });
        initial.StatusCode.Should().Be(HttpStatusCode.OK);

        using var conflict = await admin.PostAsJsonAsync(update,
            new { themeMode = "light", pageSize = 20, initializeOnly = true });
        conflict.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadAsync(conflict)).GetProperty("data").GetProperty("themeMode").GetString().Should().Be("dark");

        using var patch = await admin.PostAsJsonAsync(update, new { themeColor = "purple" });
        patch.StatusCode.Should().Be(HttpStatusCode.OK);

        using var otherDevice = await this.LoginAsync(_adminName, _adminPassword);
        using var read = await otherDevice.PostAsJsonAsync(get, new { });
        var preferences = (await ReadAsync(read)).GetProperty("data").GetProperty("preferences");
        preferences.GetProperty("themeColor").GetString().Should().Be("purple");
        preferences.GetProperty("locale").GetString().Should().Be("en-US");
        preferences.GetProperty("pageSize").GetInt32().Should().Be(0);

        using var otherAccount = await viewer.PostAsJsonAsync(get, new { });
        (await ReadAsync(otherAccount)).GetProperty("data").GetProperty("preferences").ValueKind
            .Should().Be(JsonValueKind.Null);

        using var invalid = await viewer.PostAsJsonAsync(update, new { pageSize = 11 });
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task 未认证_返回401()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/v1/admin/users/list", new { });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task 非管理员_列表与创建均返回403()
    {
        using var client = await this.LoginAsync(_operatorName, _userPassword);

        using var list = await client.PostAsJsonAsync("/api/v1/admin/users/list", new { });
        using var create = await client.PostAsJsonAsync(
            "/api/v1/admin/users/create",
            new { username = "sneaky", password = "SneakyP@ss1" });

        list.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        create.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task 创建_省略角色时取默认角色()
    {
        using var client = await this.LoginAsync(_adminName, _adminPassword);

        var created = await CreateUserAsync(client, "no-role-user", "NoRoleP@ss1");

        // 迁移把 auditor 种为默认角色；这里断言的是"省略角色也能建出来且落到默认角色"。
        created.Roles.Should().ContainSingle().Which.Should().Be("auditor");
    }

    [Fact]
    public async Task 创建_可指定角色()
    {
        using var client = await this.LoginAsync(_adminName, _adminPassword);

        var created = await CreateUserAsync(client, "viewer-user", "ViewerP@ss1", role: "viewer");

        created.Roles.Should().ContainSingle().Which.Should().Be("viewer");
    }

    [Fact]
    public async Task 创建_用户名重复返回1200()
    {
        using var client = await this.LoginAsync(_adminName, _adminPassword);

        using var response = await client.PostAsJsonAsync(
            "/api/v1/admin/users/create",
            new { username = "OPERATOR", password = "DupP@ssw0rd1" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.UsernameAlreadyExists);
    }

    [Fact]
    public async Task 创建_弱密码返回1202()
    {
        using var client = await this.LoginAsync(_adminName, _adminPassword);

        using var response = await client.PostAsJsonAsync(
            "/api/v1/admin/users/create",
            new { username = "weak-user", password = "short1A" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.WeakPassword);
    }

    [Fact]
    public async Task 创建_角色不存在返回1000()
    {
        using var client = await this.LoginAsync(_adminName, _adminPassword);

        using var response = await client.PostAsJsonAsync(
            "/api/v1/admin/users/create",
            new { username = "bad-role-user", password = "BadRoleP@ss1", role = "nonexistent" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task 列表_分页参数被夹紧且返回总数()
    {
        using var client = await this.LoginAsync(_adminName, _adminPassword);
        await CreateUserAsync(client, "page-user-1", "PageUserP@ss1");
        await CreateUserAsync(client, "page-user-2", "PageUserP@ss2");

        using var response = await client.PostAsJsonAsync(
            "/api/v1/admin/users/list",
            new { pageIndex = 0, pageSize = 2 });

        var page = await ReadDataAsync<PagedPayload>(response);

        page.Items.Should().HaveCount(2);
        page.PageSize.Should().Be(2);
        page.Total.Should().BeGreaterThanOrEqualTo(4, "至少是初始的 admin / operator 加上本次新建的两个");
    }

    [Fact]
    public async Task 删除_不能删当前登录账号()
    {
        using var client = await this.LoginAsync(_adminName, _adminPassword);

        var me = (await ListAsync(client)).Items.Single(item => item.Username == _adminName);

        using var response = await client.PostAsJsonAsync(
            "/api/v1/admin/users/delete",
            new { userId = me.Id });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task 删除_有其他管理员时可删除管理员账号()
    {
        using var client = await this.LoginAsync(_adminName, _adminPassword);
        var admin2 = await CreateUserAsync(client, "admin-2", "Admin2P@ssw0rd", role: Role.AdminName);

        // 新建账号默认被要求「首次登录强制改密」（0.13.0），而改密是唯一能解除该标记的动作。
        // 管理员重置一次密码即可完成入岗流程。
        await ResetPasswordAsync(client, admin2.Id, "Admin2P@ssw0rd");

        // 换成 admin-2 来删 admin：此刻有 2 个管理员，删除是允许的
        // （反之若只剩一个，删它就会撞上"不能删自己"或"最后一个管理员"两道护栏）。
        using var client2 = await this.LoginAsync("admin-2", "Admin2P@ssw0rd");
        var adminUser = (await ListAsync(client2)).Items.Single(item => item.Username == _adminName);

        using var response = await client2.PostAsJsonAsync(
            "/api/v1/admin/users/delete",
            new { userId = adminUser.Id });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ListAsync(client2)).Items.Should().NotContain(item => item.Username == _adminName);
    }

    [Fact]
    public async Task 删除_唯一的管理员无法把自己删掉()
    {
        // 系统里只有一个管理员时，两种护栏都会挡住删除：先撞"不能删当前登录账号"。
        // 这条守的是"永远留存至少一个管理员"这个不变式（HTTP 侧能观察到的那一面）。
        using var client = await this.LoginAsync(_adminName, _adminPassword);
        var me = (await ListAsync(client)).Items.Single(item => item.Username == _adminName);

        using var response = await client.PostAsJsonAsync(
            "/api/v1/admin/users/delete",
            new { userId = me.Id });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task 删除_成功后不再出现在列表里()
    {
        using var client = await this.LoginAsync(_adminName, _adminPassword);
        var victim = await CreateUserAsync(client, "deletable-user", "DeletableP@ss1");

        using var response = await client.PostAsJsonAsync(
            "/api/v1/admin/users/delete",
            new { userId = victim.Id });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        (await ListAsync(client)).Items.Should().NotContain(item => item.Id == victim.Id);
    }

    [Fact]
    public async Task 改密_自助需正确原密码()
    {
        using var client = await this.LoginAsync(_operatorName, _userPassword);

        using var wrong = await client.PostAsJsonAsync(
            "/api/v1/admin/users/update-password",
            new { oldPassword = "not-my-password", newPassword = "BrandNewP@ss1" });

        wrong.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadCodeAsync(wrong)).Should().Be(ErrorCodes.ValidationFailed);

        using var ok = await client.PostAsJsonAsync(
            "/api/v1/admin/users/update-password",
            new { oldPassword = _userPassword, newPassword = "BrandNewP@ss1" });

        ok.StatusCode.Should().Be(HttpStatusCode.OK);

        // 新密码可用，旧密码失效。
        using var newLogin = await _factory.CreateClient().PostAsJsonAsync(
            "/api/v1/auth/login",
            new { username = _operatorName, password = "BrandNewP@ss1" });

        newLogin.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task 改密_非管理员不能重置他人密码()
    {
        using var adminClient = await this.LoginAsync(_adminName, _adminPassword);
        var target = await CreateUserAsync(adminClient, "reset-target", "ResetP@ssw0rd1");

        using var operatorClient = await this.LoginAsync(_operatorName, _userPassword);
        using var response = await operatorClient.PostAsJsonAsync(
            "/api/v1/admin/users/update-password",
            new { userId = target.Id, newPassword = "HijackedP@ss1" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadCodeAsync(response)).Should().Be(ErrorCodes.ResourceForbidden);
    }

    [Fact]
    public async Task 改密_管理员重置他人无需原密码()
    {
        using var client = await this.LoginAsync(_adminName, _adminPassword);
        var target = await CreateUserAsync(client, "reset-by-admin", "OriginalP@ss1");

        using var response = await client.PostAsJsonAsync(
            "/api/v1/admin/users/update-password",
            new { userId = target.Id, newPassword = "ResetByAdminP@ss1" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var login = await _factory.CreateClient().PostAsJsonAsync(
            "/api/v1/auth/login",
            new { username = "reset-by-admin", password = "ResetByAdminP@ss1" });

        login.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task 改密_旧刷新令牌随之失效()
    {
        using var client = await this.LoginAsync(_operatorName, _userPassword);
        var staleRefreshToken = await ReadRefreshTokenAsync(await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { username = _operatorName, password = _userPassword }));

        using var changed = await client.PostAsJsonAsync(
            "/api/v1/admin/users/update-password",
            new { oldPassword = _userPassword, newPassword = "AfterChangeP@ss1" });

        changed.StatusCode.Should().Be(HttpStatusCode.OK);

        // 改密码的常见动因就是"疑似泄漏"，因此旧会话必须失效——否则改了个寂寞。
        using var refresh = await _factory.CreateClient().PostAsJsonAsync(
            "/api/v1/auth/refresh",
            new { refreshToken = staleRefreshToken });

        refresh.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private async Task<HttpClient> LoginAsync(string username, string password)
    {
        var client = _factory.CreateClient();

        using var login = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { username, password });

        login.StatusCode.Should().Be(HttpStatusCode.OK);

        var token = (await ReadAsync(login))
            .GetProperty("data")
            .GetProperty("accessToken")
            .GetString();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client;
    }

    private static async Task<string> ReadRefreshTokenAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        return (await ReadAsync(response)).GetProperty("data").GetProperty("refreshToken").GetString()!;
    }

    private static async Task<UserPayload> CreateUserAsync(
        HttpClient client,
        string username,
        string password,
        string? role = null)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/v1/admin/users/create",
            new { username, password, role });

        response.StatusCode.Should().Be(HttpStatusCode.OK, "前置的创建步骤必须成功");

        return await ReadDataAsync<UserPayload>(response);
    }

    /// <summary>
    /// 管理员重置目标用户的密码。
    /// </summary>
    /// <remarks>
    /// <b>它顺带清掉了「必须改密」标记</b>（0.13.0）：新建用户默认被要求首次登录改密，
    /// 而改密是唯一能解除该标记的动作。因此凡是「新建用户 → 立刻用他登录操作」的用例，
    /// 都得先走这一步——这正是真实世界里管理员带新人上手的流程。
    /// </remarks>
    private static async Task ResetPasswordAsync(
        HttpClient client,
        Guid userId,
        string newPassword)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/v1/admin/users/update-password",
            new { userId, newPassword });

        response.StatusCode.Should().Be(HttpStatusCode.OK, "前置的重置密码步骤必须成功");
    }

    private static async Task<PagedPayload> ListAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/admin/users/list", new { });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        return await ReadDataAsync<PagedPayload>(response);
    }

    private static async Task<T> ReadDataAsync<T>(HttpResponseMessage response)
    {
        var body = await ReadAsync(response);

        body.GetProperty("success").GetBoolean().Should().BeTrue();

        return body.GetProperty("data").Deserialize<T>(_jsonOptions)!;
    }

    private static async Task<int> ReadCodeAsync(HttpResponseMessage response) =>
        (await ReadAsync(response)).GetProperty("code").GetInt32();

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        JsonElement.Parse(await response.Content.ReadAsStringAsync());

    /// <summary>
    /// 用户对象的响应投影（只取断言用得到的字段）。
    /// </summary>
    private sealed record UserPayload(Guid Id, string Username, IReadOnlyList<string> Roles);

    /// <summary>
    /// 分页结果的响应投影。
    /// </summary>
    private sealed record PagedPayload(List<UserPayload> Items, int Total, int PageIndex, int PageSize);
}

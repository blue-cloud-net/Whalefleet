using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

using Whalefleet.Agent.Transport;
using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Abstractions.Agents;
using Whalefleet.Application.Abstractions.Persistence;
using Whalefleet.Core.Permissions;
using Whalefleet.Core.Users;
using Whalefleet.Infrastructure.Agents;

using Xunit;

namespace Whalefleet.IntegrationTests.Agent;

public sealed class AgentEndpointTests
{
    [Fact]
    public async Task EdgePairingIsSingleUseAndRetainsStandbyOnPassiveLists()
    {
        using var factory = new ApiFactory();
        using var admin = await CreateAdminAsync(factory);
        using var agent = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });
        using var add = await admin.PostAsJsonAsync("/api/v1/admin/hosts/agent/create",
            new { name = "edge-test", connection = new { mode = "edge" } });
        add.EnsureSuccessStatusCode();

        using var unavailable = await admin.PostAsync("/api/v1/hosts/edge-test/agent/connect", null);
        Assert.Equal(HttpStatusCode.BadGateway, unavailable.StatusCode);

        using var issue = await admin.PostAsync("/api/v1/admin/hosts/edge-test/agent/pairing/create", null);
        issue.EnsureSuccessStatusCode();
        var code = (await ReadAsync(issue)).GetProperty("data").GetProperty("code").GetString()!;
        var identity = new AgentIdentity(Guid.NewGuid(), "0.17.0", DockerTunnel.ProtocolVersion);
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var input = new AgentEnrollment(identity, code, key);

        using var http = factory.CreateClient();
        using var insecure = await http.PostAsJsonAsync(AgentProtocol.EnrollPath, input);
        Assert.Equal(HttpStatusCode.BadRequest, insecure.StatusCode);
        using var enrollment = await agent.PostAsJsonAsync(AgentProtocol.EnrollPath, input);
        Assert.Equal(HttpStatusCode.NoContent, enrollment.StatusCode);
        using var replay = await agent.PostAsJsonAsync(AgentProtocol.EnrollPath,
            input with { Identity = identity with { InstallationId = Guid.NewGuid() } });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        agent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            $"{identity.InstallationId:N}.{key}");
        using (var checkIn = await agent.PostAsJsonAsync(AgentProtocol.CheckInPath, identity))
        {
            checkIn.EnsureSuccessStatusCode();
            Assert.Null((await checkIn.Content.ReadFromJsonAsync<AgentWake>())!.Ticket);
        }

        using var list = await admin.PostAsJsonAsync("/api/v1/hosts/list", new { });
        list.EnsureSuccessStatusCode();
        var host = (await ReadAsync(list)).GetProperty("data").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "edge-test");
        Assert.Equal("standby", host.GetProperty("agentState").GetString());

        using (var checkIn = await agent.PostAsJsonAsync(AgentProtocol.CheckInPath, identity))
        {
            checkIn.EnsureSuccessStatusCode();
            Assert.Null((await checkIn.Content.ReadFromJsonAsync<AgentWake>())!.Ticket);
        }

        using var browserApi = await agent.PostAsJsonAsync("/api/v1/hosts/list", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, browserApi.StatusCode);
        using var revoke = await admin.PostAsync("/api/v1/admin/hosts/edge-test/agent/pairing/revoke", null);
        revoke.EnsureSuccessStatusCode();
        using var revoked = await agent.PostAsJsonAsync(AgentProtocol.CheckInPath, identity);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    [Fact]
    public async Task CandidateCanBePreparedAndCanceledWithoutReplacingSocketHost()
    {
        using var factory = new ApiFactory();
        using var admin = await CreateAdminAsync(factory);
        using var prepared = await admin.PostAsJsonAsync(
            "/api/v1/admin/hosts/local/agent/migration/prepare",
            new { mode = "edge" });
        prepared.EnsureSuccessStatusCode();
        Assert.Equal("unpaired", (await ReadAsync(prepared)).GetProperty("data").GetProperty("state").GetString());

        using var list = await admin.PostAsync("/api/v1/admin/hosts/list", null);
        list.EnsureSuccessStatusCode();
        var local = (await ReadAsync(list)).GetProperty("data").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "local");
        Assert.Equal("socket", local.GetProperty("type").GetString());

        var hostId = local.GetProperty("id").GetGuid();
        var operations = factory.Services.GetRequiredService<HostOperations>();
        using (await operations.QuiesceAsync(hostId, CancellationToken.None))
        {
            using var blocked = await admin.PostAsync("/api/v1/admin/hosts/local/agent/migration/cancel", null);
            Assert.Equal(HttpStatusCode.BadGateway, blocked.StatusCode);
        }

        using var cancel = await admin.PostAsync("/api/v1/admin/hosts/local/agent/migration/cancel", null);
        cancel.EnsureSuccessStatusCode();
        var store = factory.Services.GetRequiredService<AgentConnectionStore>();
        Assert.Null(await store.FindAsync(hostId, CancellationToken.None));
    }

    [Fact]
    public async Task DirectConfigurationRequiresRevocationAndValidHttpsAddress()
    {
        using var factory = new ApiFactory();
        using var admin = await CreateAdminAsync(factory);
        const string root = "/api/v1/admin/hosts";
        var credential = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var configuration = new { mode = "direct", endpoint = "https://localhost:1", credential };

        using var invalid = await admin.PostAsJsonAsync($"{root}/agent/create", new
        {
            name = "direct-test",
            connection = configuration with { endpoint = "http://localhost:1" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        using var created = await admin.PostAsJsonAsync($"{root}/agent/create",
            new { name = "direct-test", connection = configuration });
        created.EnsureSuccessStatusCode();
        using var beforeRevocation = await admin.PostAsJsonAsync($"{root}/direct-test/agent/configure", configuration);
        Assert.Equal(HttpStatusCode.BadRequest, beforeRevocation.StatusCode);

        using var revoked = await admin.PostAsync($"{root}/direct-test/agent/pairing/revoke", null);
        revoked.EnsureSuccessStatusCode();

        var store = factory.Services.GetRequiredService<AgentConnectionStore>();
        var binding = (await store.ListAsync(CancellationToken.None)).Single(item => item.HostName == "direct-test");
        await store.FinishRevocationAsync(binding, CancellationToken.None);
        using var status = await admin.PostAsync($"{root}/direct-test/agent/migration/status", null);
        status.EnsureSuccessStatusCode();
        Assert.Equal("unpaired", (await ReadAsync(status)).GetProperty("data").GetProperty("state").GetString());

        var rotated = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var updated = await admin.PostAsJsonAsync($"{root}/direct-test/agent/configure",
            configuration with { credential = rotated });
        updated.EnsureSuccessStatusCode();
        var payload = await updated.Content.ReadAsStringAsync();
        Assert.DoesNotContain(rotated, payload, StringComparison.Ordinal);
    }

    private static async Task<HttpClient> CreateAdminAsync(ApiFactory factory)
    {
        const string password = "StrongP@ss123";
        using var scope = factory.Services.CreateScope();
        var service = scope.ServiceProvider;
        await TestAccounts.CreateUserAsync(service.GetRequiredService<IUserRepository>(),
            service.GetRequiredService<IUserRoleAssignmentRepository>(), "admin",
            service.GetRequiredService<IPasswordHasher>().Hash(password),
            (await service.GetRequiredService<IRoleRepository>().FindByNameAsync(Role.AdminName))!);
        var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "admin", password });
        login.EnsureSuccessStatusCode();
        var accessToken = (await ReadAsync(login)).GetProperty("data").GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();
}

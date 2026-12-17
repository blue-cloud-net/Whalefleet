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
using Whalefleet.IntegrationTests.Infrastructure;

using Xunit;

namespace Whalefleet.IntegrationTests.Agent;

public sealed class AgentMigrationTests
{
    private const string _adminRoot = "/api/v1/admin/hosts";

    [Fact]
    public async Task ConfirmWithoutCandidateReportsMissingCandidate()
    {
        using var factory = new ApiFactory();
        using var admin = await CreateAdminAsync(factory);

        using var confirmed = await admin.PostAsync($"{_adminRoot}/local/agent/migration/confirm", null);
        Assert.Equal(HttpStatusCode.BadRequest, confirmed.StatusCode);
        Assert.Contains(
            "缺少可确认的 Agent 候选连接",
            await confirmed.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
    }

    [DockerFact]
    public async Task ConfirmReportsUnreachableWhileCandidateIsStillUnpaired()
    {
        using var factory = new ApiFactory();
        using var admin = await CreateAdminAsync(factory);

        using var prepared = await admin.PostAsJsonAsync(
            $"{_adminRoot}/local/agent/migration/prepare",
            new { mode = "edge" });
        prepared.EnsureSuccessStatusCode();

        using var confirmed = await admin.PostAsync($"{_adminRoot}/local/agent/migration/confirm", null);
        Assert.Equal(HttpStatusCode.BadGateway, confirmed.StatusCode);
        Assert.Contains("Agent 管理会话不可用", await confirmed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [DockerFact]
    public async Task ConfirmPromotesSocketHostWhenAgentReachesTheSameEngine()
    {
        using var factory = new ApiFactory();
        using var admin = await CreateAdminAsync(factory);
        using var agent = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });

        using var prepared = await admin.PostAsJsonAsync(
            $"{_adminRoot}/local/agent/migration/prepare",
            new { mode = "edge" });
        prepared.EnsureSuccessStatusCode();

        using var issue = await admin.PostAsync($"{_adminRoot}/local/agent/pairing/create", null);
        issue.EnsureSuccessStatusCode();
        var code = (await ReadAsync(issue)).GetProperty("data").GetProperty("code").GetString()!;
        var identity = new AgentIdentity(Guid.NewGuid(), "0.17.0", DockerTunnel.ProtocolVersion);
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var enrollment = await agent.PostAsJsonAsync(
            AgentProtocol.EnrollPath,
            new AgentEnrollment(identity, code, key));
        Assert.Equal(HttpStatusCode.NoContent, enrollment.StatusCode);

        using var list = await admin.PostAsync($"{_adminRoot}/list", null);
        list.EnsureSuccessStatusCode();
        var local = (await ReadAsync(list)).GetProperty("data").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "local");
        var hostId = local.GetProperty("id").GetGuid();

        var store = factory.Services.GetRequiredService<AgentConnectionStore>();
        var sessions = factory.Services.GetRequiredService<AgentSessions>();
        var binding = await store.FindAsync(hostId, CancellationToken.None);
        Assert.NotNull(binding);

        // 配对完成后仓储里的绑定带了 installation id，需要让会话感知这次修订
        sessions.Observe(binding!);

        var confirmTask = admin.PostAsync($"{_adminRoot}/local/agent/migration/confirm", null);
        var wake = await WaitForWakeAsync(sessions, binding!, identity);
        Assert.NotNull(wake.Ticket);
        Assert.NotNull(wake.SessionId);

        // 测试扮演 Agent 侧：把平台侧隧道收到的帧转发给本地 Docker socket
        var connectionId = Guid.NewGuid().ToString("N");
        using var agentTunnel = new DockerTunnel(wake.SessionId!.Value,
            (frame, _) =>
            {
                sessions.Receive(hostId, connectionId, frame);
                return Task.CompletedTask;
            },
            DockerAvailability.DefaultSocketPath);
        var registered = sessions.Register(binding!, wake.Ticket, wake.SessionId!.Value, connectionId, identity,
            (frame, _) =>
            {
                agentTunnel.Receive(frame);
                return Task.CompletedTask;
            },
            () => { });
        Assert.True(registered);

        using var confirmed = await confirmTask;
        confirmed.EnsureSuccessStatusCode();
        Assert.Equal("connected", (await ReadAsync(confirmed)).GetProperty("data").GetProperty("state").GetString());

        using var after = await admin.PostAsync($"{_adminRoot}/list", null);
        after.EnsureSuccessStatusCode();
        var promoted = (await ReadAsync(after)).GetProperty("data").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "local");
        Assert.Equal("agent", promoted.GetProperty("type").GetString());
        Assert.Equal("connected", promoted.GetProperty("agentState").GetString());
    }

    private static async Task<AgentWake> WaitForWakeAsync(
        AgentSessions sessions, AgentBinding binding, AgentIdentity identity)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var wake = sessions.CheckIn(binding, identity);
            if (wake.Ticket is not null)
            {
                return wake;
            }

            await Task.Delay(50);
        }

        return new AgentWake(null, null);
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

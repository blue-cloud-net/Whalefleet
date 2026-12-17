using System.Formats.Tar;
using System.Net;
using System.Security.Cryptography;
using System.Text;

using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Whalefleet.Agent.Transport;
using Whalefleet.Application.Common;
using Whalefleet.Infrastructure.Docker;
using Whalefleet.IntegrationTests.Infrastructure;
using Xunit;

namespace Whalefleet.IntegrationTests.Agent;

public sealed class AgentTransportTests
{
    [DockerFact]
    public async Task BothDirectionsAndAllTransportsPreserveDockerStream()
    {
        var image = DockerAvailability.ShellImageReference;
        Assert.NotNull(image);

        using var docker = new DockerClientBuilder().Build();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var container = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
        {
            Image = image,
            Entrypoint = ["/bin/sh", "-c", "sleep 180"],
        }, ct);

        try
        {
            Assert.True(await docker.Containers.StartContainerAsync(container.ID, null, ct));
            foreach (var transport in new[]
            {
                HttpTransportType.WebSockets,
                HttpTransportType.ServerSentEvents,
                HttpTransportType.LongPolling,
            })
            {
                await VerifyAsync(container.ID, transport, agentDials: false, ct);
                await VerifyAsync(container.ID, transport, agentDials: true, ct);
            }
        }
        finally
        {
            await docker.Containers.RemoveContainerAsync(container.ID, new ContainerRemoveParameters { Force = true });
        }
    }

    [Fact]
    public async Task DisconnectDuringWriteReportsAnUnconfirmedResult()
    {
        DockerTunnel? tunnel = null;
        using var lifetime = tunnel = new DockerTunnel(Guid.NewGuid(), (frame, _) =>
        {
            if (frame.Kind == TunnelFrameKind.Open)
            {
                tunnel!.Receive(frame with { Kind = TunnelFrameKind.Opened });
            }
            else if (frame.Kind == TunnelFrameKind.Data)
            {
                tunnel!.Dispose();
            }

            return Task.CompletedTask;
        });
        using var docker = AgentDockerTransport.CreateClient(lifetime, NullLogger.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var exception = await Assert.ThrowsAsync<BusinessException>(() =>
            docker.Containers.StartContainerAsync("agent-disconnect-test", null, timeout.Token));
        Assert.Equal(ErrorCodes.HostUnreachable, exception.Code);
        Assert.Contains("操作结果待确认", exception.Message, StringComparison.Ordinal);
    }

    private static async Task VerifyAsync(
        string containerId, HttpTransportType transport, bool agentDials, CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton<Relay>();
        builder.Services.AddSignalR();
        await using var app = builder.Build();
        app.MapHub<RelayHub>("/agent", options => options.Transports = transport);
        await app.StartAsync(ct);

        var address = new Uri(new Uri(Assert.Single(app.Urls)), "/agent");
        await using var client = new HubConnectionBuilder().WithUrl(address, options =>
        {
            options.HttpMessageHandlerFactory = _ => new HttpClientHandler { UseProxy = false };
            options.WebSocketConfiguration = socket => socket.Proxy = null;
        }).Build();
        var relay = app.Services.GetRequiredService<Relay>();
        var hub = app.Services.GetRequiredService<IHubContext<RelayHub>>();
        var sessionId = Guid.NewGuid();
        using var serverTunnel = new DockerTunnel(sessionId,
            (frame, token) => hub.Clients.Client(relay.ConnectionId!).SendAsync("Frame", frame, token),
            agentDials ? null : "/var/run/docker.sock");
        relay.Tunnel = serverTunnel;
        using var clientTunnel = new DockerTunnel(sessionId,
            (frame, token) => client.SendAsync("Frame", frame, token),
            agentDials ? "/var/run/docker.sock" : null);
        using var receiver = client.On<TunnelFrame>("Frame", clientTunnel.Receive);
        await client.StartAsync(ct);
        await client.InvokeAsync("Register", ct);
        using var docker = AgentDockerTransport.CreateClient(
            agentDials ? serverTunnel : clientTunnel,
            NullLogger.Instance);

        await docker.System.PingAsync(ct);
        var exec = await docker.Exec.CreateContainerExecAsync(containerId, new ContainerExecCreateParameters
        {
            Cmd = ["/bin/sh", "-c", "cat; printf 'eof'"],
            AttachStdin = true,
            AttachStdout = true,
            AttachStderr = true,
        }, ct);

        using var stream = await docker.Exec.StartContainerExecAsync(
            exec.ID, new ContainerExecStartParameters { Detach = false }, ct);
        var payload = RandomNumberGenerator.GetBytes(1024 * 1024);
        using var result = new MemoryStream();
        var read = stream.CopyOutputToAsync(Stream.Null, result, Stream.Null, ct);
        var archive = VerifyArchiveAsync(docker, containerId, payload, ct);
        await stream.WriteAsync(payload, 0, payload.Length, ct);
        await docker.System.PingAsync(ct);
        stream.CloseWrite();
        await read;
        var bytes = result.ToArray();
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(bytes.AsSpan(0, payload.Length)));
        Assert.Equal("eof", Encoding.UTF8.GetString(bytes.AsSpan(payload.Length)));
        await archive;
        await client.StopAsync(ct);
    }

    private static async Task VerifyArchiveAsync(
        IDockerClient docker, string containerId, byte[] payload, CancellationToken ct)
    {
        const string name = "agent-test.bin";
        using var file = new MemoryStream(payload, writable: false);
        using var tar = new MemoryStream();
        await using (var writer = new TarWriter(tar, leaveOpen: true))
        {
            await writer.WriteEntryAsync(new UstarTarEntry(TarEntryType.RegularFile, name) { DataStream = file }, ct);
        }

        tar.Position = 0;
        await docker.Containers.ExtractArchiveToContainerAsync(
            containerId, new CopyToContainerParameters { Path = "/tmp" }, tar, ct);
        var response = await docker.Containers.GetArchiveFromContainerAsync(
            containerId, new ContainerPathStatParameters { Path = $"/tmp/{name}" }, false, ct);
        using var archive = response.Stream;
        Assert.NotNull(archive);
        await using var reader = new TarReader(archive);
        var entry = await reader.GetNextEntryAsync(cancellationToken: ct);
        Assert.NotNull(entry?.DataStream);
        Assert.Equal(payload.Length, entry.Length);
        var downloaded = new byte[payload.Length];
        await entry.DataStream.ReadExactlyAsync(downloaded, ct);
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(downloaded));
    }

    public sealed class Relay
    {
        public string? ConnectionId { get; set; }

        public DockerTunnel? Tunnel { get; set; }
    }

    public sealed class RelayHub(Relay relay) : Hub
    {
        public void Register() => relay.ConnectionId = this.Context.ConnectionId;

        public void Frame(TunnelFrame frame) => relay.Tunnel!.Receive(frame);
    }
}

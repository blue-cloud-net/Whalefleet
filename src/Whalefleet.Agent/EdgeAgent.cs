using System.Net;
using System.Net.Http.Headers;

using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

using Whalefleet.Agent.Transport;

namespace Whalefleet.Agent;

internal sealed record EdgeSettings(Uri Platform, string? PairingCode, string SocketPath);

internal sealed class EdgeAgent(AgentInstallation installation, EdgeSettings settings, ILogger<EdgeAgent> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = settings.Platform,
            Timeout = TimeSpan.FromSeconds(10),
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            $"{installation.Identity.InstallationId:N}.{installation.Credential}");

        string? pendingCode = settings.PairingCode;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var response = await http.PostAsJsonAsync(
                    AgentProtocol.CheckInPath, installation.Identity, stoppingToken).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.Unauthorized && !String.IsNullOrWhiteSpace(pendingCode))
                {
                    using var enrollment = await http.PostAsJsonAsync(AgentProtocol.EnrollPath,
                        new AgentEnrollment(installation.Identity, pendingCode, installation.Credential),
                        stoppingToken).ConfigureAwait(false);
                    enrollment.EnsureSuccessStatusCode();
                    pendingCode = null;
                }
                else
                {
                    response.EnsureSuccessStatusCode();
                    pendingCode = null;
                    var wake = await response.Content.ReadFromJsonAsync<AgentWake>(
                        cancellationToken: stoppingToken).ConfigureAwait(false);
                    if (wake is { Ticket: { } ticket, SessionId: { } sessionId })
                    {
                        await this.ConnectAsync(ticket, sessionId, stoppingToken).ConfigureAwait(false);
                        continue;
                    }
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested
                && exception is HttpRequestException or IOException or HubException or OperationCanceledException)
            {
                logger.LogWarning("Edge Agent 通信失败（{ErrorType}），将重试", exception.GetType().Name);
            }

            await Task.Delay(AgentProtocol.Interval + TimeSpan.FromMilliseconds(Random.Shared.Next(-750, 751)),
                stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task ConnectAsync(Guid ticket, Guid sessionId, CancellationToken stoppingToken)
    {
        var hubUrl = new Uri(settings.Platform, AgentProtocol.HubPath);
        await using var connection = new HubConnectionBuilder().WithUrl(hubUrl, options =>
        {
            options.AccessTokenProvider = () =>
                Task.FromResult<string?>($"{installation.Identity.InstallationId:N}.{installation.Credential}");
            options.HttpMessageHandlerFactory = handler =>
            {
                if (handler is HttpClientHandler client)
                {
                    client.AllowAutoRedirect = false;
                }

                return handler;
            };
        }).Build();

        using var tunnel = new DockerTunnel(sessionId,
            (frame, token) => connection.SendAsync(AgentProtocol.FrameMethod, frame, token), settings.SocketPath);
        using var receiver = connection.On<TunnelFrame>(AgentProtocol.FrameMethod, tunnel.Receive);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += _ =>
        {
            tunnel.Dispose();
            disconnected.TrySetResult();
            return Task.CompletedTask;
        };

        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        handshake.CancelAfter(TimeSpan.FromSeconds(15));
        await connection.StartAsync(handshake.Token).ConfigureAwait(false);
        await connection.InvokeAsync("Register", ticket, sessionId, handshake.Token).ConfigureAwait(false);

        while (connection.State == HubConnectionState.Connected)
        {
            await connection.SendAsync("Heartbeat", stoppingToken).ConfigureAwait(false);
            if (await Task.WhenAny(disconnected.Task, Task.Delay(AgentProtocol.Interval, stoppingToken))
                    .ConfigureAwait(false) == disconnected.Task)
            {
                break;
            }

            stoppingToken.ThrowIfCancellationRequested();
        }
    }
}

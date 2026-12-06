
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Whalefleet.Agent;
using Whalefleet.Agent.Transport;

var builder = WebApplication.CreateBuilder(args);
var settings = builder.Configuration.GetSection("Agent");
var dataPath = settings["DataPath"] ?? "/app/data";
var socketPath = settings["DockerSocket"] ?? "/var/run/docker.sock";
var mode = settings["Mode"] ?? "edge";
if (!Path.IsPathFullyQualified(dataPath) || !Path.IsPathFullyQualified(socketPath))
{
    throw new InvalidOperationException("Agent 数据目录和 Docker socket 必须使用绝对路径");
}

var installation = AgentInstallation.Load(dataPath, settings["DirectCredential"], mode);
if (args.Contains("--identity", StringComparer.Ordinal))
{
    Console.WriteLine(installation.Identity.InstallationId);
    return;
}

builder.Services.AddSingleton(installation);

if (String.Equals(mode, "edge", StringComparison.Ordinal))
{
    using var host = CreateEdgeHost(args, installation, settings["PlatformUrl"], settings["PairingCode"], socketPath);
    await host.RunAsync().ConfigureAwait(false);
    return;
}

if (!String.Equals(mode, "direct", StringComparison.Ordinal))
{
    throw new InvalidOperationException("Agent:Mode 必须是 direct 或 edge");
}

builder.Services.AddSignalR();
builder.Services.AddSingleton(new DirectSession(socketPath));
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<HostMetricsCollector>();
var app = builder.Build();

app.Use(async (context, next) =>
{
    if (!context.Request.IsHttps || !installation.Authenticate(context.Request.Headers.Authorization.ToString()))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    await next(context).ConfigureAwait(false);
});

app.MapHub<DirectAgentHub>(AgentProtocol.HubPath);
app.MapPost(AgentProtocol.RevokePath, (Guid installationId, DirectSession session) =>
{
    if (installationId != installation.Identity.InstallationId)
    {
        return Results.NotFound();
    }

    installation.Revoke();
    session.Disconnect();
    return Results.NoContent();
});
await app.RunAsync().ConfigureAwait(false);

static IHost CreateEdgeHost(
    string[] args, AgentInstallation installation, string? platformUrl, string? pairingCode, string socketPath)
{
    if (!Uri.TryCreate(platformUrl, UriKind.Absolute, out var uri)
        || uri.Scheme != Uri.UriSchemeHttps
        || !String.IsNullOrEmpty(uri.UserInfo)
        || !String.IsNullOrEmpty(uri.Query)
        || !String.IsNullOrEmpty(uri.Fragment))
    {
        throw new InvalidOperationException("Edge Agent 需要合法的 HTTPS 平台地址");
    }

    var builder = Host.CreateApplicationBuilder(args);
    builder.Services.AddSingleton(installation);
    builder.Services.AddSingleton(new EdgeSettings(uri, pairingCode, socketPath));
    builder.Services.TryAddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<HostMetricsCollector>();
    builder.Services.AddHostedService<EdgeAgent>();
    return builder.Build();
}

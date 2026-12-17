using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

using Whalefleet.Infrastructure.Persistence;

namespace Whalefleet.Api.Configuration;

/// <summary>
/// 恢复期间限制外部管理请求和后台服务。
/// </summary>
internal sealed class RestoreActivationGate(PlatformRestoreFiles files, bool switching)
{
    private readonly TaskCompletionSource _activated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _shuttingDown;
    private readonly bool _requiresActivation = switching || files.IsAwaitingActivation;

    public bool IsSwitching { get; } = switching;

    public bool IsPending => _requiresActivation && !_activated.Task.IsCompleted;

    public void BeginShutdown() => _shuttingDown = true;

    public Task WaitAsync(CancellationToken cancellationToken) =>
        this.IsPending ? _activated.Task.WaitAsync(cancellationToken) : Task.CompletedTask;

    public void Activate()
    {
        files.Activate();
        _activated.TrySetResult();
    }

    public static void AddWorkerGate(IServiceCollection services)
    {
        for (var index = 0; index < services.Count; index++)
        {
            var descriptor = services[index];
            if (descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationType is { } workerType)
            {
                services[index] = ServiceDescriptor.Singleton<IHostedService>(provider =>
                {
                    var gate = provider.GetRequiredService<RestoreActivationGate>();
                    var worker = (IHostedService)ActivatorUtilities.CreateInstance(provider, workerType);
                    return gate.IsPending ? new GatedWorker(gate, worker) : worker;
                });
            }
        }
    }

    public static void UseRequestGate(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var gate = context.RequestServices.GetRequiredService<RestoreActivationGate>();
            var path = context.Request.Path;
            if ((gate.IsPending || gate._shuttingDown)
                && (path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWithSegments("/ws", StringComparison.OrdinalIgnoreCase))
                && !path.StartsWithSegments("/api/v1/auth", StringComparison.OrdinalIgnoreCase)
                && !path.StartsWithSegments("/api/v1/me/preferences", StringComparison.OrdinalIgnoreCase)
                && !path.Equals(
                    new PathString("/api/v1/admin/users/update-password"),
                    StringComparison.OrdinalIgnoreCase)
                && !path.StartsWithSegments("/api/v1/admin/backups", StringComparison.OrdinalIgnoreCase)
                && !path.StartsWithSegments("/api/v1/backups", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = "30";
                return;
            }

            await next(context).ConfigureAwait(false);
        });
    }

    private sealed class GatedWorker(RestoreActivationGate gate, IHostedService inner)
        : BackgroundService, IAsyncDisposable
    {
        private bool _started;

        public override Task StartAsync(CancellationToken cancellationToken)
        {
            if (gate.IsPending)
            {
                return base.StartAsync(cancellationToken);
            }

            _started = true;
            return inner.StartAsync(cancellationToken);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await gate.WaitAsync(stoppingToken).ConfigureAwait(false);
            await inner.StartAsync(stoppingToken).ConfigureAwait(false);
            _started = true;
            if (inner is BackgroundService background && background.ExecuteTask is { } execution)
            {
                await execution.WaitAsync(stoppingToken).ConfigureAwait(false);
            }
        }

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            await base.StopAsync(cancellationToken).ConfigureAwait(false);
            if (_started)
            {
                await inner.StopAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        public async ValueTask DisposeAsync()
        {
            this.Dispose();
            if (inner is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else if (inner is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}

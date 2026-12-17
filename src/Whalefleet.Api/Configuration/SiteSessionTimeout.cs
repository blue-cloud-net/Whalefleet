using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Common;

namespace Whalefleet.Api.Configuration;

internal static class SiteSessionTimeout
{
    public static void UseSiteSessionTimeout(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.Value?.ToLowerInvariant()
                    is "/api/v1/auth/login" or "/api/v1/auth/logout" or "/api/v1/auth/refresh"
                || !Guid.TryParse(context.User.FindFirst(JwtClaimNames.SessionId)?.Value, out var sessionId))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            var store = context.RequestServices.GetRequiredService<ISiteSettingsStore>();
            var clock = context.RequestServices.GetRequiredService<TimeProvider>();
            if (!await store.HasSessionTimeAsync(sessionId, clock.GetUtcNow().UtcDateTime, context.RequestAborted)
                .ConfigureAwait(false))
            {
                throw new BusinessException(ErrorCodes.Unauthenticated, "登录态已过期，请重新登录");
            }

            if (!context.Request.Path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            using var monitorCancellation = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            var monitor = MonitorAsync(store, clock, sessionId, context.Abort, monitorCancellation.Token);
            try
            {
                await next(context).ConfigureAwait(false);
            }
            finally
            {
                await monitorCancellation.CancelAsync().ConfigureAwait(false);
                await monitor.ConfigureAwait(false);
            }
        });
    }

    public static async Task MonitorAsync(
        ISiteSettingsStore store,
        TimeProvider clock,
        Guid sessionId,
        Action disconnect,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await store.HasSessionTimeAsync(sessionId, clock.GetUtcNow().UtcDateTime, cancellationToken)
                    .ConfigureAwait(false))
                {
                    disconnect();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }
}

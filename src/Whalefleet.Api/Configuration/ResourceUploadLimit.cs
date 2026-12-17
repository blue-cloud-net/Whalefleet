using Microsoft.AspNetCore.Http;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Common;

namespace Whalefleet.Api.Configuration;

internal static class ResourceUploadLimit
{
    private static readonly object _requestLimit = new();

    public static async Task<long> GetAsync(
        HttpContext context,
        long deploymentLimit,
        CancellationToken cancellationToken)
    {
        if (context.Items.TryGetValue(_requestLimit, out var stored) && stored is long limit)
        {
            return limit;
        }

        var settings = await context.RequestServices.GetRequiredService<ISiteSettingsStore>()
            .GetAsync(cancellationToken).ConfigureAwait(false);
        var effective = Math.Min(settings.MaxUploadBytes ?? deploymentLimit, deploymentLimit);
        context.Items[_requestLimit] = effective;
        return effective;
    }

    public static void EnsureLength(long length, long limit)
    {
        if (length > limit)
        {
            throw new BusinessException(ErrorCodes.UploadTooLarge, $"上传体积超过上限（{limit} 字节）");
        }
    }
}

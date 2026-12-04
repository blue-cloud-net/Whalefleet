using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

using Whalefleet.Application.Files;

namespace Whalefleet.Api.Configuration;

// Multipart 元数据占用固定预算，端点仍按实际文件字节检查精确上限。
internal sealed class BoundedMultipartUploadFilter(IOptions<FilesOptions> options) : IAsyncResourceFilter
{
    private const int _formOverheadBytes = 64 * 1024;

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var http = context.HttpContext;
        var limit = await ResourceUploadLimit.GetAsync(http, options.Value.MaxUploadBytes, http.RequestAborted)
            .ConfigureAwait(false);
        var bodyLimit = Math.Min(limit, Int64.MaxValue - _formOverheadBytes) + _formOverheadBytes;
        ResourceUploadLimit.EnsureLength(http.Request.ContentLength ?? 0, bodyLimit);

        var body = http.Request.Body;
        await using var bounded = new LimitedReadStream(body, bodyLimit);
        http.Request.Body = bounded;
        try
        {
            await next().ConfigureAwait(false);
        }
        finally
        {
            http.Request.Body = body;
        }
    }
}

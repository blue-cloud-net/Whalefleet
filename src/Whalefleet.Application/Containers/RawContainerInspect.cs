using System.Text.Json;

using Docker.DotNet;
using Docker.DotNet.Handler.Abstractions;

namespace Whalefleet.Application.Containers;

/// <summary>
/// 在 SDK 把 Docker 响应投影成 inspect 模型之前先把它捕获下来。
/// </summary>
public sealed class RawContainerInspect(IAuthProvider inner) : IAuthProvider
{
    private static readonly AsyncLocal<Capture?> _current = new();

    /// <inheritdoc />
    public bool TlsEnabled => inner.TlsEnabled;

    /// <inheritdoc />
    public HttpMessageHandler ConfigureHandler(HttpMessageHandler handler) =>
        new InspectHandler(inner.ConfigureHandler(handler));

    /// <summary>
    /// 用配置好的 Docker 客户端读取原始 JSON。
    /// </summary>
    public static async Task<JsonElement> ReadAsync(
        IDockerClient client,
        string id,
        CancellationToken cancellationToken)
    {
        var previous = _current.Value;
        var capture = new Capture($"/containers/{id}/json");
        _current.Value = capture;
        try
        {
            try
            {
                await client.Containers.InspectContainerAsync(id, cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException) when (capture.Body is not null)
            {
                // SDK 模型表达不了时，原始响应仍然可用。
            }

            using var json = JsonDocument.Parse(
                capture.Body ?? throw new InvalidOperationException("Missing Docker inspect response"));
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("Docker inspect must return a JSON object");
            }

            return json.RootElement.Clone();
        }
        finally
        {
            _current.Value = previous;
        }
    }

    private sealed record Capture(string Path)
    {
        public byte[]? Body { get; set; }
    }

    private sealed class InspectHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (_current.Value is { } capture && response.IsSuccessStatusCode &&
                request.Method == HttpMethod.Get &&
                request.RequestUri?.AbsolutePath.EndsWith(capture.Path, StringComparison.Ordinal) == true)
            {
                try
                {
                    capture.Body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    response.Dispose();
                    throw;
                }
            }

            return response;
        }
    }
}

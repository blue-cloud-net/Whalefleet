using System.Text.Json;

using Docker.DotNet;
using Docker.DotNet.Handler.Abstractions;

namespace Whalefleet.Application.Containers;

/// <summary>Captures the Docker response before the SDK projects it onto its inspect model.</summary>
public sealed class RawContainerInspect(IAuthProvider inner) : IAuthProvider
{
    private static readonly AsyncLocal<Capture?> _current = new();

    /// <inheritdoc />
    public bool TlsEnabled => inner.TlsEnabled;

    /// <inheritdoc />
    public HttpMessageHandler ConfigureHandler(HttpMessageHandler handler) =>
        new InspectHandler(inner.ConfigureHandler(handler));

    /// <summary>Reads the original JSON using the configured Docker client.</summary>
    public static async Task<JsonElement> ReadAsync(IDockerClient client, string id, CancellationToken cancellationToken)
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
                // The raw response remains usable when the SDK model cannot represent it.
            }

            using var json = JsonDocument.Parse(capture.Body ?? throw new InvalidOperationException("Missing Docker inspect response"));
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException("Docker inspect must return a JSON object");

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

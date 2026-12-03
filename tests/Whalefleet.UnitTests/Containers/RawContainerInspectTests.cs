using System.Net;

using Docker.DotNet;
using Docker.DotNet.Handler.Abstractions;
using Docker.DotNet.NativeHttp;

using FluentAssertions;
using Xunit;

using Whalefleet.Application.Containers;

namespace Whalefleet.UnitTests.Containers;

public sealed class RawContainerInspectTests
{
    [Fact]
    public async Task ConcurrentReadsPreserveUnknownFieldsAndNumericTokens()
    {
        await using var daemon = new FakeDockerDaemon((HttpListenerRequest request) =>
        {
            var id = request.Url!.Segments[^2].TrimEnd('/');
            return (200, $$$"""{"Id":"{{{id}}}","Future":{"Large":9007199254740993,"Empty":null}}""");
        });
        using var client = new DockerClientBuilder().WithEndpoint(daemon.Endpoint)
            .WithAuthProvider(new RawContainerInspect(NoopAuthProvider.Instance))
            .WithTransportOptions(new NativeHttpTransportOptions
            {
                ConfigureHandler = handler => handler.UseProxy = false,
            }).Build();

        var results = await Task.WhenAll(
            RawContainerInspect.ReadAsync(client, "mysql", CancellationToken.None),
            RawContainerInspect.ReadAsync(client, "worker", CancellationToken.None));

        results[0].GetProperty("Id").GetString().Should().Be("mysql");
        results[1].GetProperty("Id").GetString().Should().Be("worker");
        results[0].GetProperty("Future").GetRawText().Should().Be("""{"Large":9007199254740993,"Empty":null}""");
        daemon.CallCount.Should().Be(2);
    }
}

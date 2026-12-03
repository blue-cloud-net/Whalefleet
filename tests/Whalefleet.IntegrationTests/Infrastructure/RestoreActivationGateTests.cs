using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Whalefleet.Api.Configuration;
using Whalefleet.Infrastructure.Persistence;

using Xunit;

namespace Whalefleet.IntegrationTests.Infrastructure;

public sealed class RestoreActivationGateTests
{
    [Fact]
    public async Task HostedWorkerStartsOnlyAfterActivation()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var files = new PlatformRestoreFiles(Path.Combine(root.FullName, "whalefleet.db"));
            PlatformRestoreFiles.CreatePrivateDirectory(files.Root);
            File.WriteAllText(Path.Combine(files.Root, "awaiting-activation"), "1");
            var gate = new RestoreActivationGate(files, switching: false);
            var probe = new WorkerProbe();
            var services = new ServiceCollection()
                .AddSingleton(gate)
                .AddSingleton(probe)
                .AddHostedService<ProbeWorker>();
            RestoreActivationGate.AddWorkerGate(services);

            await using var provider = services.BuildServiceProvider();
            var worker = provider.GetRequiredService<IHostedService>();
            await worker.StartAsync(CancellationToken.None);
            Assert.True(gate.IsPending);
            Assert.False(probe.Started.Task.IsCompleted);

            gate.Activate();
            await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(gate.IsPending);
            Assert.False(files.IsAwaitingActivation);
            await worker.StopAsync(CancellationToken.None);
            Assert.True(probe.Stopped);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class WorkerProbe
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Stopped { get; set; }
    }

    private sealed class ProbeWorker(WorkerProbe probe) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            probe.Started.TrySetResult();
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            probe.Stopped = true;
            return Task.CompletedTask;
        }
    }
}

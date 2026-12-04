using Whalefleet.Infrastructure.Persistence;

using Xunit;

namespace Whalefleet.IntegrationTests.Infrastructure;

public sealed class PlatformRestoreFilesTests
{
    [Fact]
    public void InterruptedSwitchRestoresOriginalDatabaseWalAndKeys()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var database = Path.Combine(directory.FullName, "instance.sqlite");
            var wal = database + "-wal";
            var jwt = Path.Combine(directory.FullName, "jwt.key");
            var legacy = Path.Combine(directory.FullName, "registry.key");
            File.WriteAllText(database, "old");
            File.WriteAllText(wal, "old wal");
            File.WriteAllText(jwt, "old jwt");
            File.WriteAllText(legacy, "old registry");

            var restore = new PlatformRestoreFiles(database);
            PlatformRestoreFiles.CreatePrivateDirectory(restore.CandidateDirectory);
            File.WriteAllText(Path.Combine(restore.CandidateDirectory, "whalefleet.db"), "new");
            File.WriteAllText(Path.Combine(restore.CandidateDirectory, "jwt.key"), "new jwt");

            restore.Queue();
            Assert.True(restore.ApplyBeforeStartup());
            Assert.Equal("new", File.ReadAllText(database));
            Assert.Equal("new jwt", File.ReadAllText(jwt));
            Assert.False(File.Exists(wal));
            Assert.False(File.Exists(legacy));

            Assert.False(new PlatformRestoreFiles(database).ApplyBeforeStartup());
            Assert.Equal("old", File.ReadAllText(database));
            Assert.Equal("old wal", File.ReadAllText(wal));
            Assert.Equal("old jwt", File.ReadAllText(jwt));
            Assert.Equal("old registry", File.ReadAllText(legacy));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void CompletedSwitchWaitsAcrossRestartsForActivation()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var database = Path.Combine(directory.FullName, "instance.sqlite");
            File.WriteAllText(database, "old");
            var restore = new PlatformRestoreFiles(database);
            PlatformRestoreFiles.CreatePrivateDirectory(restore.CandidateDirectory);
            File.WriteAllText(Path.Combine(restore.CandidateDirectory, "whalefleet.db"), "new");

            restore.Queue();
            Assert.True(restore.ApplyBeforeStartup());
            restore.CompleteStartup();

            var restarted = new PlatformRestoreFiles(database);
            Assert.False(restarted.ApplyBeforeStartup());
            Assert.True(restarted.IsAwaitingActivation);
            Assert.Equal("new", File.ReadAllText(database));

            restarted.Activate();
            Assert.False(new PlatformRestoreFiles(database).IsAwaitingActivation);

            restarted.RollBack();
            Assert.Equal("old", File.ReadAllText(database));
            Assert.False(restarted.WasActivated);
            Assert.True(restarted.WasRolledBack);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}

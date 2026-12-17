using System.IO.Compression;

using Microsoft.Data.Sqlite;
using Xunit;

using Whalefleet.Infrastructure.Persistence;

namespace Whalefleet.IntegrationTests.Infrastructure;

public sealed class PlatformBackupArchiveTests
{
    [Fact]
    public async Task RoundTripIncludesCommittedWalDataAndBothKeys()
    {
        var cancellationToken = CancellationToken.None;
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(root.FullName, "live.db");
            var staging = root.CreateSubdirectory("staging");
            var restored = root.CreateSubdirectory("restored");
            var jwtKey = new string('x', 64);
            var repositoryKey = new byte[32];
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "jwt.key"), jwtKey, cancellationToken);
            await File.WriteAllBytesAsync(
                Path.Combine(root.FullName, "registry.key"),
                repositoryKey,
                cancellationToken);

            await using var connection = new SqliteConnection($"Data Source={source};Pooling=False");
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA user_version = 17;
                CREATE TABLE backup_test (value INTEGER);
                INSERT INTO backup_test VALUES (42);
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);

            using var archive = new MemoryStream();
            await PlatformBackupArchive.WriteAsync(source, staging.FullName, archive, false, cancellationToken);
            archive.Position = 0;
            await PlatformBackupArchive.ValidateAndExtractAsync(
                archive,
                restored.FullName,
                1024 * 1024,
                17,
                cancellationToken);

            Assert.Equal(
                jwtKey,
                await File.ReadAllTextAsync(Path.Combine(restored.FullName, "jwt.key"), cancellationToken));
            Assert.Equal(
                repositoryKey,
                await File.ReadAllBytesAsync(Path.Combine(restored.FullName, "repository.key"), cancellationToken));

            var restoredPath = Path.Combine(restored.FullName, PlatformBackupArchive._databaseEntry);
            await using var restoredConnection = new SqliteConnection($"Data Source={restoredPath};Pooling=False");
            await restoredConnection.OpenAsync(cancellationToken);
            await using var query = restoredConnection.CreateCommand();
            query.CommandText = "SELECT value FROM backup_test";
            Assert.Equal(42L, await query.ExecuteScalarAsync(cancellationToken));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RejectsUnexpectedArchiveEntryBeforeWritingFiles()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var buffer = new MemoryStream();
            using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                archive.CreateEntry("../jwt.key");
            }

            buffer.Position = 0;
            await Assert.ThrowsAsync<InvalidDataException>(() => PlatformBackupArchive.ValidateAndExtractAsync(
                buffer, root.FullName, 1024 * 1024, 17, CancellationToken.None));
            Assert.Empty(root.EnumerateFileSystemInfos());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

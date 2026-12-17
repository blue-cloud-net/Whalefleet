using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

using Microsoft.Data.Sqlite;

namespace Whalefleet.Infrastructure.Persistence;

/// <summary>
/// 创建包含 SQLite 一致性快照及配套密钥的平台备份。
/// </summary>
public static class PlatformBackupArchive
{
    internal const string _databaseEntry = "whalefleet.db";
    internal const string _manifestEntry = "manifest.json";

    /// <summary>
    /// 将数据库快照和密钥打包。
    /// </summary>
    public static async Task WriteAsync(
        string databasePath,
        string scratchDirectory,
        Stream destination,
        bool usesExternalJwtSecret,
        CancellationToken cancellationToken,
        Action? snapshotCompleted = null)
    {
        var dataDirectory = Path.GetDirectoryName(Path.GetFullPath(databasePath))!;
        var snapshotPath = Path.Combine(scratchDirectory, _databaseEntry);
        await using var source = Open(databasePath, SqliteOpenMode.ReadOnly);
        await using var snapshot = Open(snapshotPath, SqliteOpenMode.ReadWriteCreate);
        await source.OpenAsync(cancellationToken).ConfigureAwait(false);
        await snapshot.OpenAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        source.BackupDatabase(snapshot);
        var schemaVersion = await InspectDatabaseAsync(snapshot, cancellationToken).ConfigureAwait(false);
        await snapshot.CloseAsync().ConfigureAwait(false);
        snapshotCompleted?.Invoke();

        using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        await AddEntryAsync(archive, entries, _databaseEntry, snapshotPath, cancellationToken)
            .ConfigureAwait(false);

        if (!usesExternalJwtSecret)
        {
            await AddEntryAsync(archive, entries, "jwt.key", Path.Combine(dataDirectory, "jwt.key"), cancellationToken)
                .ConfigureAwait(false);
        }

        var repositoryKey = Path.Combine(dataDirectory, "repository.key");
        if (!File.Exists(repositoryKey))
        {
            repositoryKey = Path.Combine(dataDirectory, "registry.key");
        }

        if (File.Exists(repositoryKey))
        {
            await AddEntryAsync(archive, entries, "repository.key", repositoryKey, cancellationToken)
                .ConfigureAwait(false);
        }

        await using var manifestStream = archive.CreateEntry(_manifestEntry).Open();
        await JsonSerializer.SerializeAsync(
            manifestStream,
            new BackupManifest(1, schemaVersion, DateTimeOffset.UtcNow, usesExternalJwtSecret, entries),
            JsonSerializerOptions.Web,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 校验并解开已落盘的备份。
    /// </summary>
    public static async Task ValidateAndExtractAsync(
        Stream input,
        string scratchDirectory,
        long maxExpandedBytes,
        int maxSchemaVersion,
        CancellationToken cancellationToken)
    {
        // 调用方先将上传流限额写入受保护的暂存文件，避免 ZipArchive 在内存里缓存整个包。
        if (!input.CanSeek)
        {
            throw new ArgumentException("The backup must be staged on a seekable stream.", nameof(input));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxExpandedBytes);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        long remaining = maxExpandedBytes;
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName is not (_databaseEntry or _manifestEntry or "jwt.key" or "repository.key")
                || !files.TryAdd(entry.FullName, entry)
                || entry.Length > remaining)
            {
                throw new InvalidDataException("The backup contains an invalid, duplicate, or oversized entry.");
            }

            remaining -= entry.Length;
        }

        if (!files.TryGetValue(_manifestEntry, out var manifestEntry) || manifestEntry.Length is <= 0 or > 8192)
        {
            throw new InvalidDataException("The backup manifest is missing or invalid.");
        }

        await using var manifestStream = manifestEntry.Open();
        var manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(
            manifestStream, JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false);
        if (manifest?.FormatVersion != 1
            || manifest.SchemaVersion <= 0
            || manifest.SchemaVersion > maxSchemaVersion
            || manifest.Entries is null
            || !files.ContainsKey(_databaseEntry)
            || files.ContainsKey("jwt.key") == manifest.UsesExternalJwtSecret
            || manifest.Entries.Count != files.Count - 1)
        {
            throw new InvalidDataException("The backup format, schema, or declared entries are invalid.");
        }

        files.Remove(_manifestEntry);
        foreach (var (name, entry) in files)
        {
            if (!manifest.Entries.TryGetValue(name, out var expectedHash)
                || (name == "repository.key" && entry.Length != 32)
                || (name == "jwt.key" && entry.Length is < 32 or > 8192))
            {
                throw new InvalidDataException("The backup entry declaration is invalid.");
            }

            await using var source = entry.Open();
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Options = FileOptions.Asynchronous,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            await using var destination = new FileStream(Path.Combine(scratchDirectory, name), options);
            var buffer = new byte[81920];
            long written = 0;
            int count;
            while ((count = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
            {
                written += count;
                if (written > entry.Length)
                {
                    throw new InvalidDataException("A backup entry exceeds its declared size.");
                }

                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            }

            destination.Position = 0;
            var hash = Convert.ToHexStringLower(
                await SHA256.HashDataAsync(destination, cancellationToken).ConfigureAwait(false));
            if (destination.Length != entry.Length || !String.Equals(hash, expectedHash, StringComparison.Ordinal))
            {
                throw new InvalidDataException("A backup entry failed its integrity check.");
            }
        }

        await using var database = Open(Path.Combine(scratchDirectory, _databaseEntry), SqliteOpenMode.ReadOnly);
        await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (await InspectDatabaseAsync(database, cancellationToken).ConfigureAwait(false) != manifest.SchemaVersion)
        {
            throw new InvalidDataException("The backup database schema does not match the manifest.");
        }
    }

    /// <summary>
    /// 确认备份中存在能登录并接管的全局管理员。
    /// </summary>
    public static async Task EnsureRecoverableAdministratorAsync(string directory, CancellationToken cancellationToken)
    {
        await using var database = Open(Path.Combine(directory, _databaseEntry), SqliteOpenMode.ReadOnly);
        await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = database.CreateCommand();
        command.CommandText = """
            SELECT EXISTS (
                SELECT 1
                FROM users u
                INNER JOIN user_role_assignments a ON a.user_id = u.id
                WHERE u.is_deleted = 0 AND u.is_disabled = 0 AND u.password_hash <> ''
                    AND a.is_deleted = 0 AND a.host_id IS NULL AND a.container_id IS NULL
                    AND a.role_id = '00000000-0000-0000-0000-0000000000a1'
            )
            """;
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1L)
        {
            throw new InvalidDataException("The backup has no enabled administrator.");
        }
    }

    private static async Task AddEntryAsync(
        ZipArchive archive,
        Dictionary<string, string> entries,
        string name,
        string path,
        CancellationToken cancellationToken)
    {
        await using var input = File.OpenRead(path);
        await using var output = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        int count;
        while ((count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
        {
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
        }

        entries.Add(name, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static async Task<int> InspectDatabaseAsync(SqliteConnection database, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not "ok")
        {
            throw new InvalidDataException("The backup database failed its integrity check.");
        }

        command.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        return version > 0 ? version : throw new InvalidDataException("The backup database has no schema version.");
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode) =>
        new(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());

    private sealed record BackupManifest(
        int FormatVersion,
        int SchemaVersion,
        DateTimeOffset CreatedAt,
        bool UsesExternalJwtSecret,
        Dictionary<string, string> Entries);
}

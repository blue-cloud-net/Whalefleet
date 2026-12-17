namespace Whalefleet.Infrastructure.Persistence;

/// <summary>
/// 在数据库尚未打开时切换平台文件。调用方必须独占数据卷。
/// </summary>
public sealed class PlatformRestoreFiles
{
    private static readonly string[] _instanceFiles =
        ["jwt.key", "repository.key", "registry.key", "initial-admin.txt"];
    private readonly string _database;
    private readonly string _root;

    /// <summary>
    /// 使用目标实例的数据库路径初始化文件切换器。
    /// </summary>
    public PlatformRestoreFiles(string databasePath)
    {
        _database = Path.GetFullPath(databasePath);
        _root = Path.Combine(Path.GetDirectoryName(_database)!, ".platform-restore");
    }

    /// <summary>
    /// 同卷恢复工作目录。
    /// </summary>
    public string Root => _root;

    /// <summary>
    /// 调用方已验证的候选文件目录。
    /// </summary>
    public string CandidateDirectory => Path.Combine(_root, "candidate");

    /// <summary>
    /// 切换成功后等待管理员确认接管。
    /// </summary>
    public bool IsAwaitingActivation => File.Exists(this.PathFor("awaiting-activation"));

    /// <summary>
    /// 最近一次切换因中断或失败已回滚。
    /// </summary>
    public bool WasRolledBack => File.Exists(this.PathFor("rolled-back"));

    /// <summary>
    /// 最近一次恢复已确认接管。
    /// </summary>
    public bool WasActivated => File.Exists(this.PathFor("activated"));

    /// <summary>
    /// 已有确认的恢复或正在切换文件。
    /// </summary>
    public bool IsQueued => File.Exists(this.PathFor("queued")) || File.Exists(this.PathFor("switching"));

    /// <summary>
    /// 登记一次已经验证并确认的恢复。
    /// </summary>
    public void Queue()
    {
        if (this.IsAwaitingActivation || File.Exists(this.PathFor("switching")))
        {
            throw new InvalidOperationException("A platform restore is already in progress.");
        }

        if (!File.Exists(Path.Combine(this.CandidateDirectory, PlatformBackupArchive._databaseEntry)))
        {
            throw new InvalidOperationException("The validated restore database is missing.");
        }

        var rollback = this.PathFor("rollback");
        if (Directory.Exists(rollback))
        {
            if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(rollback) < TimeSpan.FromHours(24))
            {
                throw new InvalidOperationException("An earlier rollback set is still retained.");
            }

            Directory.Delete(rollback, recursive: true);
        }

        File.Delete(this.PathFor("rolled-back"));
        File.Delete(this.PathFor("activated"));
        WriteMarker(this.PathFor("queued"));
    }

    /// <summary>
    /// 启动前处理上次中断的切换，或应用已确认的候选文件。
    /// </summary>
    public bool ApplyBeforeStartup()
    {
        if (File.Exists(this.PathFor("switching")))
        {
            this.RollBack();
            return false;
        }

        if (!File.Exists(this.PathFor("queued")))
        {
            return false;
        }

        var rollback = this.PathFor("rollback");
        if (Directory.Exists(rollback))
        {
            // queued 先于原始文件复制落盘。没有 switching 时现网文件仍是原件。
            Directory.Delete(rollback, recursive: true);
        }

        CreatePrivateDirectory(rollback);
        try
        {
            foreach (var (name, target) in this.Targets())
            {
                if (File.Exists(target))
                {
                    CopyDurably(target, Path.Combine(rollback, name));
                }
            }

            // 有切换标记后，原始文件集始终可用于幂等回滚。
            WriteMarker(this.PathFor("switching"));
            File.Delete(this.PathFor("queued"));
        }
        catch
        {
            if (!File.Exists(this.PathFor("switching")))
            {
                Directory.Delete(rollback, recursive: true);
            }

            throw;
        }

        try
        {
            this.ReplaceTargets(this.CandidateDirectory);
            return true;
        }
        catch
        {
            this.RollBack();
            throw;
        }
    }

    /// <summary>
    /// 候选数据库完成初始化后进入接管确认状态。
    /// </summary>
    public void CompleteStartup()
    {
        File.Move(this.PathFor("switching"), this.PathFor("awaiting-activation"));
    }

    /// <summary>
    /// 恢复切换前的文件。调用时数据库连接必须全部关闭。
    /// </summary>
    public void RollBack()
    {
        if (!File.Exists(this.PathFor("switching")) && !this.IsAwaitingActivation && !this.WasActivated)
        {
            throw new InvalidOperationException("There is no platform restore to roll back.");
        }

        var rollback = this.PathFor("rollback");
        if (!Directory.Exists(rollback))
        {
            throw new InvalidOperationException("The platform rollback set is missing.");
        }

        if (!File.Exists(this.PathFor("switching")))
        {
            var state = this.IsAwaitingActivation ? "awaiting-activation" : "activated";
            File.Move(this.PathFor(state), this.PathFor("switching"));
        }

        this.ReplaceTargets(rollback);
        if (!this.WasRolledBack)
        {
            WriteMarker(this.PathFor("rolled-back"));
        }

        File.Delete(this.PathFor("queued"));
        File.Delete(this.PathFor("awaiting-activation"));
        File.Delete(this.PathFor("activated"));
        File.Delete(this.PathFor("switching"));
        Directory.Delete(rollback, recursive: true);
    }

    /// <summary>
    /// 管理员确认让恢复实例接管。
    /// </summary>
    public void Activate()
    {
        if (this.IsAwaitingActivation)
        {
            File.Move(this.PathFor("awaiting-activation"), this.PathFor("activated"));
        }
    }

    /// <summary>
    /// 创建仅由当前进程身份访问的暂存目录。
    /// </summary>
    public static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private string PathFor(string name) => Path.Combine(_root, name);

    private IEnumerable<(string Name, string Target)> Targets()
    {
        yield return (PlatformBackupArchive._databaseEntry, _database);
        yield return (PlatformBackupArchive._databaseEntry + "-wal", _database + "-wal");
        yield return (PlatformBackupArchive._databaseEntry + "-shm", _database + "-shm");

        foreach (var name in _instanceFiles)
        {
            yield return (name, Path.Combine(Path.GetDirectoryName(_database)!, name));
        }
    }

    private void ReplaceTargets(string directory)
    {
        foreach (var (name, target) in this.Targets())
        {
            var source = Path.Combine(directory, name);
            if (File.Exists(source))
            {
                var temporary = this.PathFor("replace.tmp");
                File.Delete(temporary);
                CopyDurably(source, temporary);
                File.Move(temporary, target, overwrite: true);
            }
            else
            {
                File.Delete(target);
            }
        }
    }

    private static void WriteMarker(string path)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        stream.WriteByte(1);
        stream.Flush(flushToDisk: true);
    }

    private static void CopyDurably(string source, string destination)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var input = File.OpenRead(source);
        using var output = new FileStream(destination, options);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
    }
}

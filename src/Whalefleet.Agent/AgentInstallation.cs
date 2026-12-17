using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Whalefleet.Agent.Transport;

namespace Whalefleet.Agent;

internal sealed class AgentInstallation
{
    private readonly string _revokedPath;
    private readonly byte[] _credentialHash;

    private AgentInstallation(string path, Guid id, string credential)
    {
        _credentialHash = SHA256.HashData(Encoding.UTF8.GetBytes(credential));
        _revokedPath = Path.Combine(path, $"revoked-{Convert.ToHexString(_credentialHash)}");
        this.Credential = credential;
        this.Identity = new AgentIdentity(id, typeof(AgentInstallation).Assembly.GetName().Version!.ToString(),
            DockerTunnel.ProtocolVersion);
    }

    internal AgentIdentity Identity { get; }

    internal string Credential { get; }

    public static AgentInstallation Load(string path, string? directCredential, string mode)
    {
        Directory.CreateDirectory(path);
        var identityPath = Path.Combine(path, "identity.json");
        if (!File.Exists(identityPath))
        {
            var id = Guid.NewGuid();
            var credential = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var fileOptions = new FileStreamOptions
            {
                Access = FileAccess.Write,
                Mode = FileMode.CreateNew,
            };
            if (!OperatingSystem.IsWindows())
            {
                fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using var output = new FileStream(identityPath, fileOptions);
            JsonSerializer.Serialize(output, new StoredIdentity(id, credential));
        }

        using var input = File.OpenRead(identityPath);
        var saved = JsonSerializer.Deserialize<StoredIdentity>(input)
            ?? throw new InvalidOperationException("Agent 安装身份文件无效");
        if (mode == "direct"
            && (directCredential is null || directCredential.Length != 64 || !directCredential.All(Uri.IsHexDigit)))
        {
            throw new InvalidOperationException("直连 Agent 需要安装实例专用的随机凭据");
        }

        return new AgentInstallation(path, saved.Id, mode == "direct" ? directCredential! : saved.Credential);
    }

    public bool Authenticate(string header)
    {
        const string prefix = "Bearer ";
        return header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && header.Length <= prefix.Length + 256
            && CryptographicOperations.FixedTimeEquals(
                _credentialHash,
                SHA256.HashData(Encoding.UTF8.GetBytes(header[prefix.Length..])))
            && !File.Exists(_revokedPath);
    }

    public void Revoke() => File.WriteAllText(_revokedPath, String.Empty);

    private sealed record StoredIdentity(Guid Id, string Credential);
}

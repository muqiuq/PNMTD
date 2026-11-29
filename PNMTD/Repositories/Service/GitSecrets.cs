using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PNMTD.Models.Db;

namespace PNMTD.Repositories.Service;

/// <summary>What <c>secrets/{id}/settings</c> holds (§4.3): the access, certificate verification, the user name, when the key was made.</summary>
public sealed record RepoSettings(RepositoryAccess Access, bool SkipTlsVerify, string? Username, DateTime? KeyCreatedAt);

/// <summary>The user name and password of <c>secrets/{id}/basic</c>; never in an answer or a log.</summary>
public sealed record BasicCredentials(string Username, string Password);

/// <summary>A host key as known_hosts holds it: the host spec and the key (<c>ssh-ed25519 AAAA…</c>).</summary>
public sealed record HostKeyLine(string HostSpec, string Key)
{
    public string Type => Key.Split(' ')[0];

    public string Fingerprint => SshKeyText.Fingerprint(Key);
}

/// <summary>OpenSSH's key text: <c>type base64 [comment]</c>, its SHA256 fingerprint as ssh-keygen -l prints it.</summary>
public static class SshKeyText
{
    private static readonly string[] Types = ["ssh-ed25519", "ecdsa-sha2-nistp256", "ecdsa-sha2-nistp384", "ecdsa-sha2-nistp521", "ssh-rsa"];

    /// <summary>The key without its comment, or null when it isn't one of the key types above with valid base64.</summary>
    public static string? Normalize(string? text)
    {
        var parts = (text ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !Types.Contains(parts[0]) || parts[1].Length > 4096)
        {
            return null;
        }
        try
        {
            var blob = Convert.FromBase64String(parts[1]);
            // The blob starts with its own type, length-prefixed.
            var length = blob.Length >= 4 ? (blob[0] << 24) | (blob[1] << 16) | (blob[2] << 8) | blob[3] : -1;
            return length > 0 && blob.Length >= 4 + length && Encoding.ASCII.GetString(blob, 4, length) == parts[0] ? $"{parts[0]} {parts[1]}" : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static string Fingerprint(string key)
    {
        var parts = key.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hash = SHA256.HashData(Convert.FromBase64String(parts[1]));
        return "SHA256:" + Convert.ToBase64String(hash).TrimEnd('=');
    }

    /// <summary>The order host keys are offered in: ed25519 first.</summary>
    public static int Preference(string type) => Array.IndexOf(Types, type) is var i && i >= 0 ? i : Types.Length;
}

/// <summary>
/// The published host keys built into the image (docs/git-repositories-plan.md §5.4): github.com (and ssh.github.com on 443), gitlab.com
/// and bitbucket.org, from <c>Service/known_hosts</c>. A repository on one of them is pinned to them when it is added.
/// </summary>
public static class BuiltInHostKeys
{
    private static readonly Lazy<IReadOnlyList<HostKeyLine>> Lines = new(Load);

    public static IReadOnlyList<HostKeyLine> All => Lines.Value;

    public static IReadOnlyList<HostKeyLine> For(string hostSpec) => All.Where(l => l.HostSpec == hostSpec).ToList();

    private static IReadOnlyList<HostKeyLine> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("repositories/known_hosts")
            ?? throw new InvalidOperationException("The built-in known_hosts is missing from the assembly.");
        using var reader = new StreamReader(stream);
        return KnownHostsFile.Parse(reader.ReadToEnd());
    }
}

/// <summary>known_hosts lines: <c>hostspec type base64</c>, comments and blank lines left out.</summary>
public static class KnownHostsFile
{
    public static IReadOnlyList<HostKeyLine> Parse(string text) => text.Split('\n')
        .Select(l => l.Trim())
        .Where(l => l.Length > 0 && !l.StartsWith('#'))
        .Select(l => l.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries))
        .Where(p => p.Length == 2 && SshKeyText.Normalize(p[1]) is not null)
        .Select(p => new HostKeyLine(p[0], SshKeyText.Normalize(p[1])!))
        .ToList();

    public static string Write(IEnumerable<HostKeyLine> lines) => string.Concat(lines.Select(l => $"{l.HostSpec} {l.Key}\n"));
}

/// <summary>
/// The secrets of each repository in the git service's volume (docs/git-repositories-plan.md §4.3, §15.4): <c>secrets/{id}/</c>, 0700, with
/// <c>remote</c> (the URL, written once), <c>settings</c>, the key pair (0600), <c>basic</c> (0600), <c>known_hosts</c> and <c>offered</c>
/// (the host key the last check was offered). Nothing here ever leaves the service but public keys, fingerprints and the user name.
/// </summary>
public sealed class GitSecrets(string root)
{
    private const UnixFileMode Folder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode Secret = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly JsonSerializerOptions Json = GitServiceClient.Json;

    public string Root { get; } = root;

    public string Dir(Guid id) => Path.Combine(Root, id.ToString("D"));

    public string KeyPath(Guid id) => Path.Combine(Dir(id), "id_ed25519");

    public string KnownHostsPath(Guid id) => Path.Combine(Dir(id), "known_hosts");

    public bool Exists(Guid id) => File.Exists(Path.Combine(Dir(id), "remote"));

    /// <summary>The folder of a new repository; 409 <c>exists</c> if it has one.</summary>
    public void Create(Guid id, string url, RepoSettings settings)
    {
        if (Exists(id))
        {
            throw new GitServiceProblemException(StatusCodes.Status409Conflict, GitFailures.Exists, "The git service has this repository already.");
        }
        Directory.CreateDirectory(Root, Folder);
        if (Directory.Exists(Dir(id)))
        {
            // A creation that failed halfway.
            Directory.Delete(Dir(id), recursive: true);
        }
        Directory.CreateDirectory(Dir(id), Folder);
        WriteSettings(id, settings);
        File.WriteAllText(KnownHostsPath(id), "");
        File.SetUnixFileMode(KnownHostsPath(id), Secret);
        // Last: a repository counts as there once it has its remote.
        Write(id, "remote", url + "\n");
    }

    public string Url(Guid id) => Read(id, "remote")?.Trim() ?? throw Unknown();

    public RepoSettings Settings(Guid id) =>
        Read(id, "settings") is { } text ? JsonSerializer.Deserialize<RepoSettings>(text, Json) ?? throw Unknown() : throw Unknown();

    public void WriteSettings(Guid id, RepoSettings settings) => Write(id, "settings", JsonSerializer.Serialize(settings, Json));

    public BasicCredentials? Basic(Guid id) => Read(id, "basic") is { } text ? JsonSerializer.Deserialize<BasicCredentials>(text, Json) : null;

    public void WriteBasic(Guid id, BasicCredentials credentials) => Write(id, "basic", JsonSerializer.Serialize(credentials, Json));

    public string? PublicKey(Guid id) => Read(id, "id_ed25519.pub")?.Trim();

    public bool HasPrivateKey(Guid id) => File.Exists(KeyPath(id));

    public IReadOnlyList<HostKeyLine> Pinned(Guid id) => KnownHostsFile.Parse(Read(id, "known_hosts") ?? "");

    public void Pin(Guid id, string hostSpec, IEnumerable<string> keys) =>
        Write(id, "known_hosts", KnownHostsFile.Write(Pinned(id).Where(l => l.HostSpec != hostSpec).Concat(keys.Select(k => new HostKeyLine(hostSpec, k)))));

    public HostKeyLine? Offered(Guid id) => Read(id, "offered") is { } text ? KnownHostsFile.Parse(text).FirstOrDefault() : null;

    public void WriteOffered(Guid id, HostKeyLine line) => Write(id, "offered", KnownHostsFile.Write([line]));

    public void ClearOffered(Guid id) => File.Delete(Path.Combine(Dir(id), "offered"));

    /// <summary>Moves a key pair made next to it (<c>id_ed25519.new</c>) into place, 0600, replacing the old one.</summary>
    public void PromoteKey(Guid id, string madeAt)
    {
        File.SetUnixFileMode(madeAt, Secret);
        File.SetUnixFileMode(madeAt + ".pub", Secret);
        File.Move(madeAt + ".pub", KeyPath(id) + ".pub", overwrite: true);
        File.Move(madeAt, KeyPath(id), overwrite: true);
    }

    public void Delete(Guid id)
    {
        if (Directory.Exists(Dir(id)))
        {
            Directory.Delete(Dir(id), recursive: true);
        }
    }

    private string? Read(Guid id, string name)
    {
        var path = Path.Combine(Dir(id), name);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>Written next to the file, 0600 from the start, then moved over it.</summary>
    private void Write(Guid id, string name, string text)
    {
        var path = Path.Combine(Dir(id), name);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        using (var stream = new FileStream(temp, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = Secret,
        }))
        {
            stream.Write(Encoding.UTF8.GetBytes(text));
        }
        File.Move(temp, path, overwrite: true);
    }

    private static GitServiceProblemException Unknown() =>
        new(StatusCodes.Status404NotFound, GitFailures.UnknownRepository, "The git service doesn't know this repository.");
}

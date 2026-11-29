using PNMTD.Models.Db;

namespace PNMTD.Repositories.Service;

/// <summary>
/// The fixture mode of <c>pnmtd dev fake-git</c> (see <see cref="PNMTD.Cli.FakeGitCommand"/> for the behaviour): remotes on
/// <c>fixtures.test</c> and <c>selfsigned.fixtures.test</c> are the local repositories under <see cref="Root"/>, and the host's answers
/// (an untrusted host key, a refused password, a self-signed certificate) are played without a network.
/// </summary>
public sealed class FakeGitFixtures(string root) : IGitFixtures
{
    public const string Host = "fixtures.test";
    public const string SelfSignedHost = "selfsigned.fixtures.test";
    public const string Username = "pnmt";
    public const string Password = "fixture-token";

    /// <summary>The fixed host key <c>fixtures.test</c> offers over SSH.</summary>
    public const string HostKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIPoOPejMZ1NVt24qW2DNNPF2xWAWEqY37xvtJF01XNWj";

    public string Root { get; } = Path.GetFullPath(root);

    public FixtureResolution? Resolve(Guid id, GitRemote remote, RepoSettings settings, GitSecrets secrets)
    {
        if (remote.Host is not (Host or SelfSignedHost))
        {
            return null;
        }
        var name = remote.Path.TrimEnd('/').Split('/').Last();
        name = name.EndsWith(".git", StringComparison.Ordinal) ? name[..^4] : name;
        var folder = Path.Combine(Root, name);
        if (name.Length == 0 || name.Contains("..", StringComparison.Ordinal) || !Directory.Exists(Path.Combine(folder, ".git")))
        {
            return Failure(GitFailures.NotFound, $"No fixture repository {name} (network-docs, runbooks).");
        }
        if (remote.Scheme == RemoteScheme.Ssh)
        {
            if (!secrets.HasPrivateKey(id))
            {
                return Failure(GitFailures.KeyMissing, "The key is gone from the git service: replace it.");
            }
            var pinned = secrets.Pinned(id).Where(l => l.HostSpec == remote.HostSpec).ToList();
            if (pinned.All(l => l.Key != HostKey))
            {
                return new FixtureResolution(null, pinned.Count == 0 ? GitFailures.HostKeyUnknown : GitFailures.HostKeyChanged,
                    pinned.Count == 0
                        ? $"{remote.Host} offers a host key that isn't trusted yet: compare its fingerprint with what the server's administrators publish."
                        : $"The server's host key changed to {SshKeyText.Fingerprint(HostKey)}.",
                    new HostKeyLine(remote.HostSpec, HostKey));
            }
        }
        if (remote.Scheme == RemoteScheme.Https && remote.Host == SelfSignedHost && !settings.SkipTlsVerify)
        {
            return Failure(GitFailures.CertificateInvalid, "The server's certificate isn't trusted (SSL certificate problem: self-signed certificate).");
        }
        if (settings.Access == RepositoryAccess.HttpsBasic
            && (secrets.Basic(id) is not { } basic || basic.Username != Username || basic.Password != Password))
        {
            return Failure(GitFailures.AuthRefused, "The server refuses the user name and password (or token).");
        }
        return new FixtureResolution(new Uri(folder).AbsoluteUri, null, null, null);
    }

    private static FixtureResolution Failure(string code, string message) => new(null, code, message, null);

    /// <summary>The fixture repositories, made once with real commits (the command's doc comment lists them).</summary>
    public void Seed()
    {
        Directory.CreateDirectory(Root);
        if (!Directory.Exists(Path.Combine(Root, "network-docs", ".git")))
        {
            var docs = new LocalRemote(Path.Combine(Root, "network-docs"));
            docs.Commit("Network docs", files: new Dictionary<string, string>
            {
                ["README.md"] = "# Network docs\n\nHow the network is built and run. Start with [the VPN](docs/vpn.md).\n",
                ["docs/vpn.md"] = """
                    ---
                    description: How the branch routers dial in
                    tags: [vpn, wireguard]
                    ---

                    # VPN setup for branch offices

                    Each branch router dials the head office over WireGuard. Check the [firewall rules](firewall.md) first.

                    ![The network](images/net.png)

                    ## Steps

                    1. Create the peer on the head office's router.
                    2. Paste the configuration on the branch router.
                    3. Ping the head office's gateway.

                    """,
                ["docs/firewall.md"] = "# Firewall rules\n\nThe branch routers accept WireGuard on UDP 51820 only. Back to [the VPN](vpn.md).\n",
                ["scripts/backup.sh"] = "#!/bin/sh\n# Backs up the routers' configurations.\necho backup\n",
            }, binary: new Dictionary<string, byte[]>
            {
                ["docs/images/net.png"] = Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGOQqziBFTEMLQkABkZXgRDDjAEAAAAASUVORK5CYII="),
            }, links: new Dictionary<string, string> { ["docs/latest.md"] = "vpn.md" });
        }
        if (!Directory.Exists(Path.Combine(Root, "runbooks", ".git")))
        {
            var runbooks = new LocalRemote(Path.Combine(Root, "runbooks"));
            runbooks.Commit("Runbooks", files: new Dictionary<string, string>
            {
                ["README.md"] = "# Runbooks\n\nWhat to do when something breaks.\n",
                ["restart-router.md"] = "# Restart a router\n\n1. Tell the branch.\n2. Restart it from PNMT.\n",
                ["notes.md"] = "Notes without a heading: the page's title is the file's name.\n",
            });
        }
    }

    /// <summary>
    /// <c>POST /fixtures/{name}/commit</c>: appends a line (the given one, or a dated one) to a file (the given one, else
    /// <c>docs/vpn.md</c> in network-docs and <c>README.md</c> elsewhere) and commits it. Answers the commit.
    /// </summary>
    public string Append(string name, string? path, string? line)
    {
        if (name is not ("network-docs" or "runbooks"))
        {
            throw GitServiceProblemException.NotFound("No such fixture repository.");
        }
        var remote = new LocalRemote(Path.Combine(Root, name));
        var file = ServiceInput.Path(path ?? (name == "network-docs" ? "docs/vpn.md" : "README.md"), allowRoot: false);
        var full = Path.Combine(remote.Path, file);
        var text = File.Exists(full) ? File.ReadAllText(full) : "";
        var added = line ?? $"Updated {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC.";
        return remote.Commit($"Update {file}", files: new Dictionary<string, string> { [file] = text.TrimEnd('\n') + "\n\n" + added + "\n" });
    }
}

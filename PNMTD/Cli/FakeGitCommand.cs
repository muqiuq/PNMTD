using System.Text.Json;
using PNMTD.Repositories;
using PNMTD.Repositories.Service;

namespace PNMTD.Cli;

/// <summary>
/// <c>pnmtd dev fake-git [--port 8081] [--data &lt;dir&gt;] [--key &lt;key&gt;]</c> (docs/git-repositories-plan.md §14.4, §17): the REAL git
/// service (GitService, the same API and key), with fixture repositories instead of the internet, for a development stack and the browser
/// tests. The key is <c>--key</c>, else Repositories__ServiceKey, else <see cref="DevKey"/>; the data folder <c>--data</c>, else
/// <c>/tmp/pnmtd-fake-git</c> (the service's volume in <c>service/</c>, the fixtures in <c>fixtures/</c>).
/// <para><b>Fixtures</b>, made once with real commits (author <i>Fixture Author</i>):</para>
/// <list type="bullet">
/// <item><b>network-docs</b>: <c>README.md</c>; <c>docs/vpn.md</c> with YAML front matter (<c>description: How the branch routers dial in</c>,
///   <c>tags: [vpn, wireguard]</c>), the first heading <c># VPN setup for branch offices</c>, a relative link to <c>firewall.md</c> and the
///   relative image <c>images/net.png</c>; <c>docs/firewall.md</c> (<c># Firewall rules</c>, linking back to <c>vpn.md</c>);
///   <c>docs/images/net.png</c> (an 8×8 PNG); <c>scripts/backup.sh</c>; <c>docs/latest.md</c>, a symbolic link to <c>vpn.md</c>.</item>
/// <item><b>runbooks</b>: <c>README.md</c> (<c># Runbooks</c>), <c>restart-router.md</c> (<c># Restart a router</c>), and <c>notes.md</c>
///   without any heading.</item>
/// </list>
/// <para><b>Remotes</b>: a URL whose host is <c>fixtures.test</c> is the fixture its last path part names, with or without <c>.git</c>:
/// <c>ssh://git@fixtures.test/network-docs.git</c>, <c>git@fixtures.test:network-docs.git</c>, <c>https://fixtures.test/runbooks.git</c>.
/// Another name answers <c>not_found</c>. Every other host is the real internet (or nothing, in a container without it).</para>
/// <list type="bullet">
/// <item><b>SSH</b> (access SshKey): the key pair is really made. A check or fetch answers <c>host_key_unknown</c> with the fixed host key
///   <see cref="FakeGitFixtures.HostKey"/> (fingerprint SHA256 of it, shown in the answer) until it is trusted (<c>POST …/host-key</c>);
///   then it works. Any other pinned key answers <c>host_key_changed</c>.</item>
/// <item><b>HTTPS, public</b> (HttpsPublic): works.</item>
/// <item><b>HTTPS, basic auth</b> (HttpsBasic): user <c>pnmt</c> with password <c>fixture-token</c> works; anything else is
///   <c>auth_refused</c>.</item>
/// <item><b>Self-signed</b>: on <c>https://selfsigned.fixtures.test/&lt;name&gt;.git</c> a check or fetch answers <c>certificate_invalid</c>
///   unless the repository skips certificate verification.</item>
/// </list>
/// <para><b><c>POST /fixtures/{name}/commit</c></b> (with the key; body optional: <c>{"path": "docs/vpn.md", "line": "…"}</c>): appends the line,
/// or <i>Updated &lt;UTC time&gt;.</i>, to the file (default <c>docs/vpn.md</c> in network-docs, <c>README.md</c> in runbooks) and commits;
/// answers <c>{"commit": "…"}</c>. The next fetch of a repository on that fixture brings it, and the page linked to the file changes.</para>
/// </summary>
internal static class FakeGitCommand
{
    /// <summary>The key without <c>--key</c> or Repositories__ServiceKey: the development stack's.</summary>
    public const string DevKey = "dev-git-key-0000000000000000000000000000000000000000000000000000";

    public const string Usage = """
          dev fake-git [--port 8081] [--data <dir>] [--key <key>]
                                                Development only: the git service with fixture repositories on the
                                                host fixtures.test (SSH, HTTPS, basic auth, a self-signed certificate)
        """;

    private sealed record CommitRequest(string? Path, string? Line);

    public static int Run(string[] args, IConfiguration configuration)
    {
        var o = new CommandLine.Options(args);
        var port = int.TryParse(o.Optional("--port") ?? "8081", out var p) && p is > 0 and < 65536
            ? p : throw new CommandLineException("--port: a port number.");
        var data = Path.GetFullPath(o.Optional("--data") ?? Path.Combine(Path.GetTempPath(), "pnmtd-fake-git"));
        var key = o.Optional("--key");
        o.EnsureAllUsed();
        var options = RepositoriesCommand.Options(configuration);
        options.Port = port;
        options.DataPath = Path.Combine(data, "service");
        options.ServiceKey = key ?? (string.IsNullOrWhiteSpace(options.ServiceKey) ? DevKey : options.ServiceKey);
        var fixtures = new FakeGitFixtures(Path.Combine(data, "fixtures"));
        fixtures.Seed();
        var app = GitService.Build(options, new GitServiceExtras { Fixtures = fixtures }, map: a =>
            a.MapPost("/fixtures/{name}/commit", async (string name, HttpContext context) =>
            {
                CommitRequest? request = null;
                if (context.Request.ContentLength > 0)
                {
                    request = await JsonSerializer.DeserializeAsync<CommitRequest>(context.Request.Body, GitServiceClient.Json, context.RequestAborted);
                }
                var commit = fixtures.Append(name, request?.Path, request?.Line);
                return Results.Json(new { commit }, GitServiceClient.Json);
            }));
        Console.WriteLine($"""
            The git service with fixtures on port {port} (data in {data}). For PNMT's .env (the host as PNMT reaches this one):
              Repositories__ServiceUrl=http://<host>:{port}
              Repositories__ServiceKey={options.ServiceKey}
            Fixture remotes: ssh://git@fixtures.test/network-docs.git, https://fixtures.test/runbooks.git,
              basic auth pnmt / fixture-token, https://selfsigned.fixtures.test/network-docs.git (certificate_invalid unless skipped).
            A new commit: POST /fixtures/network-docs/commit with the key.
            """);
        app.Run();
        return 0;
    }
}

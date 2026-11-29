using PNMTD.Repositories;
using PNMTD.Repositories.Service;

namespace PNMTD.Tests.Repositories.Service;

/// <summary>What the git service accepts from a request (docs/git-repositories-plan.md §5.1, §15.2, §15.3), checked whatever the app sends.</summary>
[TestClass]
public sealed class ServiceInputTests
{
    [TestMethod]
    [DataRow("https://github.com/acme/docs.git", "https://github.com/acme/docs.git", "github.com", 443)]
    [DataRow("https://Git.Example.com:8443/acme/docs", "https://git.example.com:8443/acme/docs", "git.example.com", 8443)]
    [DataRow("ssh://git@github.com/acme/docs.git", "ssh://git@github.com/acme/docs.git", "github.com", 22)]
    [DataRow("ssh://git@ssh.github.com:443/acme/docs.git", "ssh://git@ssh.github.com:443/acme/docs.git", "ssh.github.com", 443)]
    [DataRow("git@gitlab.com:acme/docs.git", "git@gitlab.com:acme/docs.git", "gitlab.com", 22)]
    [DataRow("gitea.lan:infra/docs", "gitea.lan:infra/docs", "gitea.lan", 22)]
    [DataRow("https://10.0.0.5/infra/docs.git", "https://10.0.0.5/infra/docs.git", "10.0.0.5", 443)]
    public void TheThreeFormsAreAccepted(string url, string normalized, string host, int port)
    {
        var remote = ServiceInput.Remote(url);
        Assert.AreEqual(normalized, remote.Url);
        Assert.AreEqual(host, remote.Host);
        Assert.AreEqual(port, remote.Port);
    }

    [TestMethod]
    public void HostSpecIsKnownHostsFormOnAnotherPort()
    {
        Assert.AreEqual("github.com", ServiceInput.Remote("git@github.com:a/b.git").HostSpec);
        Assert.AreEqual("[ssh.github.com]:443", ServiceInput.Remote("ssh://git@ssh.github.com:443/a/b.git").HostSpec);
    }

    [TestMethod]
    [DataRow("http://github.com/acme/docs.git")]
    [DataRow("git://github.com/acme/docs.git")]
    [DataRow("file:///etc")]
    [DataRow("ext::sh -c touch% /tmp/pwned")]
    [DataRow("ext::ssh")]
    [DataRow("fd::17")]
    [DataRow("ftp://example.com/x.git")]
    [DataRow("-oProxyCommand=touch /tmp/pwned")]
    [DataRow("ssh://-oProxyCommand=x/a")]
    [DataRow("-host:path")]
    [DataRow("git@-host:path")]
    [DataRow("git@host:-path")]
    [DataRow("https://user:secret@github.com/acme/docs.git")]
    [DataRow("https://token@github.com/acme/docs.git")]
    [DataRow("ssh://git:secret@github.com/acme/docs.git")]
    [DataRow("https://github.com/acme/docs.git?x=1")]
    [DataRow("https://github.com/")]
    [DataRow("https://github.com/acme docs")]
    [DataRow("/srv/git/docs.git")]
    [DataRow("")]
    public void EverythingElseIsRefused(string url)
    {
        var refused = Assert.ThrowsExactly<GitServiceProblemException>(() => ServiceInput.Remote(url));
        Assert.AreEqual(GitFailures.Invalid, refused.Code);
        Assert.AreEqual(400, refused.Status);
    }

    [TestMethod]
    public void FileUrlsOnlyWhenTheTestsAllowThem()
    {
        Assert.ThrowsExactly<GitServiceProblemException>(() => ServiceInput.Remote("file:///tmp/x"));
        Assert.AreEqual(RemoteScheme.File, ServiceInput.Remote("file:///tmp/x", allowFile: true).Scheme);
    }

    [TestMethod]
    public void TheAllowlistIsEnforced()
    {
        var allowed = new RepositoryOptions { AllowedHosts = "github.com, gitea.lan" }.AllowedHostSet();
        ServiceInput.CheckAllowed(ServiceInput.Remote("git@github.com:a/b.git"), allowed);
        ServiceInput.CheckAllowed(ServiceInput.Remote("https://GITEA.LAN/a/b"), allowed);
        var refused = Assert.ThrowsExactly<GitServiceProblemException>(() => ServiceInput.CheckAllowed(ServiceInput.Remote("https://evil.example/a/b"), allowed));
        Assert.AreEqual(GitFailures.HostNotAllowed, refused.Code);
        Assert.AreEqual(422, refused.Status);
        // Empty: any host.
        ServiceInput.CheckAllowed(ServiceInput.Remote("https://evil.example/a/b"), new RepositoryOptions().AllowedHostSet());
    }

    [TestMethod]
    [DataRow("docs/vpn.md", "docs/vpn.md")]
    [DataRow("docs/", "docs")]
    [DataRow("a b/ü.md", "a b/ü.md")]
    public void GitPathsAreAccepted(string path, string expected) => Assert.AreEqual(expected, ServiceInput.Path(path, allowRoot: false));

    [TestMethod]
    [DataRow("../etc/passwd")]
    [DataRow("docs/../../x")]
    [DataRow("./x")]
    [DataRow("/etc/passwd")]
    [DataRow("-x")]
    [DataRow("a//b")]
    [DataRow("a\0b")]
    [DataRow("a\nb")]
    public void PathsThatLeaveOrConfuseAreRefused(string path) =>
        Assert.ThrowsExactly<GitServiceProblemException>(() => ServiceInput.Path(path, allowRoot: false));

    [TestMethod]
    public void TheRootIsEmptyOnlyWhereAllowed()
    {
        Assert.AreEqual("", ServiceInput.Path("", allowRoot: true));
        Assert.ThrowsExactly<GitServiceProblemException>(() => ServiceInput.Path("", allowRoot: false));
        Assert.ThrowsExactly<GitServiceProblemException>(() => ServiceInput.Path(new string('a', 1025), allowRoot: false));
    }

    [TestMethod]
    [DataRow("HEAD")]
    [DataRow("HEAD~1")]
    [DataRow("main")]
    [DataRow("abc123")]
    [DataRow("--all")]
    [DataRow("ABCDEFABCDEFABCDEFABCDEFABCDEFABCDEFABCD")]
    public void OnlyFullCommitsAreRevisions(string commit) => Assert.ThrowsExactly<GitServiceProblemException>(() => ServiceInput.Commit(commit));

    [TestMethod]
    public void FullCommitsOfBothFormats()
    {
        Assert.AreEqual(new string('a', 40), ServiceInput.Commit(new string('a', 40)));
        Assert.AreEqual(new string('0', 64), ServiceInput.Commit(new string('0', 64)));
    }

    [TestMethod]
    [DataRow("-x")]
    [DataRow("a..b")]
    [DataRow("a b")]
    [DataRow("a~1")]
    [DataRow("a^")]
    [DataRow("a:b")]
    [DataRow("@{u}")]
    [DataRow("refs/../x")]
    [DataRow("x.lock")]
    [DataRow(".hidden")]
    [DataRow("a/")]
    [DataRow("@")]
    [DataRow("")]
    public void BranchesGitWouldReadAsSomethingElseAreRefused(string branch) =>
        Assert.ThrowsExactly<GitServiceProblemException>(() => ServiceInput.Branch(branch));

    [TestMethod]
    public void OrdinaryBranches()
    {
        Assert.AreEqual("main", ServiceInput.Branch("main"));
        Assert.AreEqual("release/1.34", ServiceInput.Branch("release/1.34"));
    }

    [TestMethod]
    public void IdsAreGuids()
    {
        Assert.ThrowsExactly<GitServiceProblemException>(() => ServiceInput.Id("../x"));
        Assert.ThrowsExactly<GitServiceProblemException>(() => ServiceInput.Id(Guid.Empty.ToString()));
        var id = Guid.NewGuid();
        Assert.AreEqual(id, ServiceInput.Id(id.ToString()));
    }

    [TestMethod]
    public void KeyCommentsAreTamed() => Assert.AreEqual("pnmt:network-docs-x", ServiceInput.KeyComment("pnmt:network docs;x"));
}

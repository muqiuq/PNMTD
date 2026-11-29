using PNMTD.Api;
using PNMTD.Knowledge;
using PNMTD.Models.Db;
using PNMTD.Repositories;

namespace PNMTD.Tests.Repositories;

/// <summary>
/// What the app reads from repositories without the git service (docs/git-repositories-plan.md §5.1, §5.6, §7.2, §15.3): a linked page's
/// title from its first heading, the front matter's prefills, the URL forms, paths and commits from requests, branch names, the schedule.
/// </summary>
[TestClass]
public sealed class RepositoryTextsTests
{
    [TestMethod]
    public void TheTitleIsTheFirstHeadingAsAReaderSeesIt()
    {
        Assert.AreEqual("VPN setup for branch offices", MarkdownText.Title("# VPN setup for branch offices\n\nText.", "docs/vpn.md"));
        Assert.AreEqual("VPN setup for branches", MarkdownText.Title("Intro line.\n\n## **VPN** setup [for branches](x.md) ##\n\n# Later", "a.md"),
            "the first heading of any level, emphasis and link targets gone");
        Assert.AreEqual("Underlined title", MarkdownText.Title("Underlined title\n================\n\nBody", "a.md"));
        Assert.AreEqual("Setext two", MarkdownText.Title("Setext two\n---\n", "a.md"));
        Assert.AreEqual("Real heading", MarkdownText.Title("```\n# not a heading\n```\n\n# Real heading", "a.md"), "code blocks don't count");
        Assert.AreEqual("After front matter",
            MarkdownText.Title("---\ntitle: Ignored\ntags: [a]\n---\n# After front matter\n", "a.md"), "the front matter is skipped, its title not used");
        Assert.AreEqual("Use ssh keys", MarkdownText.Title("# Use `ssh` keys", "a.md"), "code in a heading is its text");
    }

    [TestMethod]
    public void WithoutAHeadingTheFileNameIsTheTitle()
    {
        Assert.AreEqual("Vpn setup", MarkdownText.Title("Just text, no heading.", "docs/vpn-setup.md"));
        Assert.AreEqual("Firewall rules", MarkdownText.Title("", "runbooks/firewall_rules.markdown"));
        Assert.AreEqual("Vpn setup", MarkdownText.Title("# A\n\nToo short to be a title.", "vpn-setup.md"), "a heading under 3 characters");
        Assert.AreEqual("ab.md", MarkdownText.FileTitle("x/ab.md"), "a short name keeps its extension");
        Assert.IsGreaterThanOrEqualTo(3, MarkdownText.FileTitle("a").Length);
    }

    [TestMethod]
    public void ALongTitleIsCutAtAWord()
    {
        var words = string.Join(' ', Enumerable.Repeat("word", 60));
        var title = MarkdownText.Title("# " + words, "a.md");
        Assert.IsLessThanOrEqualTo(MarkdownText.MaxTitle, title.Length);
        Assert.EndsWith("…", title);
        Assert.IsFalse(title.TrimEnd('…').EndsWith("wor", StringComparison.Ordinal), "cut at a word");
    }

    [TestMethod]
    public void TheFrontMatterGivesSummaryAndTags()
    {
        var inline = MarkdownText.FrontMatter("---\ntitle: X\ndescription: \"How the branch routers dial in\"\ntags: [vpn, WireGuard, vpn]\n---\n# X");
        Assert.AreEqual("How the branch routers dial in", inline.Description);
        CollectionAssert.AreEqual(new[] { "vpn", "WireGuard" }, inline.Tags.ToArray());
        var list = MarkdownText.FrontMatter("---\nsummary: Short\ntags:\n  - one\n  - 'two'\n...\nBody");
        Assert.AreEqual("Short", list.Description, "summary when there's no description");
        CollectionAssert.AreEqual(new[] { "one", "two" }, list.Tags.ToArray());
        var block = MarkdownText.FrontMatter("---\ndescription: >\n  Folded\n  lines\nkeywords: a, b\n---\n");
        Assert.AreEqual("Folded lines", block.Description);
        CollectionAssert.AreEqual(new[] { "a", "b" }, block.Tags.ToArray());
        var none = MarkdownText.FrontMatter("# No front matter\n---\ndescription: not this\n---");
        Assert.IsNull(none.Description);
        Assert.AreEqual(0, none.Tags.Count);
    }

    [TestMethod]
    public void OnlyTheThreeUrlFormsAreAccepted()
    {
        Assert.AreEqual("git.example.com", RepositoryUrls.Parse("git@git.example.com:infra/network-docs.git").Url!.Host);
        Assert.IsTrue(RepositoryUrls.Parse("ssh://git@git.example.com:2222/infra/docs.git").Url!.Ssh);
        var https = RepositoryUrls.Parse("https://GitHub.com/acme/docs.git").Url!;
        Assert.AreEqual("github.com", https.Host);
        Assert.IsFalse(https.Ssh);
        foreach (var bad in new[]
        {
            "", "http://github.com/a/b.git", "git://github.com/a/b.git", "file:///etc/passwd", "ext::sh -c touch% /tmp/x", "/srv/repo.git",
            "https://user:token@github.com/a/b.git", "https://user@github.com/a/b.git", "ssh://git:pw@host/a.git", "git@-oProxyCommand=x:a/b",
            "https://github.com/", "https://github.com/a/b.git?x=1", "git@host:/abs", "github.com:a/b.git", "https://host/a b.git",
        })
        {
            Assert.IsNull(RepositoryUrls.Parse(bad).Url, bad);
        }
        Assert.IsTrue(RepositoryUrls.Fits(RepositoryUrls.Parse("git@h:a/b").Url!, RepositoryAccess.SshKey));
        Assert.IsFalse(RepositoryUrls.Fits(RepositoryUrls.Parse("git@h:a/b").Url!, RepositoryAccess.HttpsBasic));
        Assert.IsFalse(RepositoryUrls.Fits(RepositoryUrls.Parse("https://h/a").Url!, RepositoryAccess.SshKey));
        Assert.AreEqual("network-docs", RepositoryUrls.NameOf("git@git.example.com:infra/network-docs.git"));
        Assert.AreEqual("pnmt:network-docs", RepositoryUrls.KeyComment("Network docs!"));
    }

    [TestMethod]
    public void PathsAndCommitsFromRequestsAreGitPaths()
    {
        Assert.AreEqual("docs/vpn.md", RepositoryPaths.Normalize("./docs/vpn.md", allowRoot: false));
        Assert.AreEqual("docs", RepositoryPaths.Normalize("/docs/", allowRoot: true));
        Assert.AreEqual("", RepositoryPaths.Normalize(null, allowRoot: true));
        foreach (var bad in new[] { "../etc/passwd", "docs/../../x", "a//b", "-rf", "a/./b", "a\0b", new string('a', 1025) })
        {
            Assert.ThrowsExactly<ApiException>(() => RepositoryPaths.Normalize(bad, allowRoot: false), bad);
        }
        Assert.ThrowsExactly<ApiException>(() => RepositoryPaths.Normalize("", allowRoot: false));
        Assert.AreEqual(new string('a', 40), RepositoryPaths.Commit(new string('A', 40)));
        Assert.AreEqual(64, RepositoryPaths.Commit(new string('b', 64)).Length);
        foreach (var bad in new[] { "HEAD", "HEAD~1", "main", "abc1234", new string('a', 41), "--upload-pack=x" })
        {
            Assert.ThrowsExactly<ApiException>(() => RepositoryPaths.Commit(bad), bad);
        }
        Assert.IsTrue(RepositoryPaths.IsMarkdown("a/B.MD"));
        Assert.IsTrue(RepositoryPaths.IsMarkdown("a.markdown"));
        Assert.IsFalse(RepositoryPaths.IsMarkdown("a.mdx"));
    }

    [TestMethod]
    public void TextIsUtf8WithoutNulAndLfsPointersAreKnown()
    {
        Assert.AreEqual("héllo", RepositoryPaths.Text("﻿héllo"u8.ToArray()));
        Assert.IsNull(RepositoryPaths.Text([0x66, 0x00, 0x67]));
        Assert.IsNull(RepositoryPaths.Text([0xC3, 0x28]));
        Assert.IsTrue(RepositoryPaths.IsLfsPointer("version https://git-lfs.github.com/spec/v1\noid sha256:abc\nsize 12\n"u8.ToArray()));
        Assert.IsNull(RepositoryPaths.Image("<svg onload=alert(1)>"u8.ToArray(), "x.png"), "markup named .png isn't an image");
        Assert.AreEqual("image/svg+xml", RepositoryPaths.Image("<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray(), "logo.svg")!.Value.ContentType);
        Assert.AreEqual(RepositoryPaths.SvgPolicy, RepositoryPaths.Image("<svg/>"u8.ToArray(), "logo.svg")!.Value.Csp);
    }

    [TestMethod]
    public void BranchNamesAreWhatGitAccepts()
    {
        foreach (var good in new[] { "main", "release/1.34", "feature-x_y", "v1.0" })
        {
            Assert.IsTrue(RepositoryService.BranchOk(good), good);
        }
        foreach (var bad in new[] { "", "-x", "a..b", "a b", "a~1", "a^", "a:b", "a?", "a*", "a[", "a\\b", "/a", "a/", "a.lock", "@", "a@{1}", "a//b" })
        {
            Assert.IsFalse(RepositoryService.BranchOk(bad), bad);
        }
    }

    [TestMethod]
    public void AFailedRepositoryTriesAgainWithinAnHour()
    {
        Assert.AreEqual(TimeSpan.FromHours(24), RepositoryFetchTask.Wait(1440, 0));
        Assert.AreEqual(TimeSpan.FromHours(1), RepositoryFetchTask.Wait(1440, 2));
        Assert.AreEqual(TimeSpan.FromMinutes(15), RepositoryFetchTask.Wait(15, 3), "a short interval stays");
        Assert.AreEqual(TimeSpan.FromMinutes(5), RepositoryFetchTask.Wait(1, 0), "never below 5 minutes");
        CollectionAssert.Contains(RepositoryOptions.FetchMinuteChoices.ToList(), RepositoryOptions.DefaultFetchMinutes);
        Assert.AreEqual(5, RepositoryOptions.FetchMinuteChoices.Min());
    }
}

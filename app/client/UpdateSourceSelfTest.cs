// SPDX-License-Identifier: GPL-2.0-only
using System;
using System.Collections.Generic;

namespace NekoDrop;

/// <summary>
/// --update-selftest: the URLs the updater would try for each choice of the
/// download source. Pure URL bookkeeping, no network: 自动 starts at github.com
/// and then walks the mirrors, 官方源 keeps to github.com, and a mirror keeps to
/// itself. A mirror only carries bytes; the SHA-256 still comes from GitHub.
/// </summary>
static class UpdateSourceSelfTest
{
    const string Url = "https://github.com/zheznanohana/nekodrop/releases/download/v9.9.9/nekodrop-9.9.9-setup.exe";
    static readonly string M1 = Updater.Mirrors[0] + Url;
    static readonly string M2 = Updater.Mirrors[1] + Url;

    public static int Run()
    {
        var failed = 0;
        void Check(string name, bool ok)
        {
            Console.WriteLine($"{name}: {(ok ? "ok" : "FAIL")}");
            if (!ok) failed++;
        }

        var github = Updater.DownloadSources(Url, "github");
        Check("github only", github.Count == 1 && github[0] == Url);

        var auto = Updater.DownloadSources(Url, "auto");
        Check("auto: github, then both mirrors", auto.Count == 3 && auto[0] == Url && auto[1] == M1 && auto[2] == M2);

        var old = Updater.DownloadSources(Url, "");
        Check("a settings file from before the picker counts as auto", old.Count == 3 && old[1] == M1);

        var first = Updater.DownloadSources(Url, Updater.Mirrors[0]);
        Check("mirror 1 alone", first.Count == 1 && first[0] == M1);

        var second = Updater.DownloadSources(Url, Updater.Mirrors[1]);
        Check("mirror 2 alone", second.Count == 1 && second[0] == M2);

        var custom = Updater.DownloadSources(Url, "https://mirror.example.com/gh");
        Check("a hand-written mirror prefix joins plainly", custom.Count == 1 && custom[0] == "https://mirror.example.com/gh/" + Url);

        foreach (var bad in new[] { "gh-proxy.com", "http://gh-proxy.com/", "https://gh-proxy.com/?x=1", "https://gh-proxy.com/#a" })
            Check($"'{bad}' falls back to auto", Updater.DownloadSources(Url, bad).Count == 3);

        // The rate-limited path (#274): the digest lives in the expanded-asset
        // fragment, next to the setup row rather than the release page.
        const string fragment = """
            <ul><li class="Box-row"><a href="/r/releases/download/v9.9.9/nekodrop-9.9.9-setup.exe.asc">sig</a>
            <span>sha256:1111111111111111111111111111111111111111111111111111111111111111</span></li>
            <li class="Box-row"><a href="/r/releases/download/v9.9.9/nekodrop-9.9.9-setup.exe">setup</a>
            <span>sha256:ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789</span></li></ul>
            """;
        Check("digest comes from the setup row", Updater.DigestFromExpandedAssets(fragment, "nekodrop-9.9.9-setup.exe") == "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789");
        Check("no setup asset, no digest", Updater.DigestFromExpandedAssets(fragment, "nekodrop-1.0.0-setup.exe") is null);
        Check("junk fragment, no digest", Updater.DigestFromExpandedAssets("<html>nope</html>", "nekodrop-9.9.9-setup.exe") is null);

        // The preview fallback reads releases.atom; a release note with a raw 0x0C
        // (form feed) makes it invalid XML, so the feed is cleaned before parsing.
        Check("control characters are stripped", Updater.StripInvalidXmlChars("a\u000Cb\u0000c\td\ne") == "abc\td\ne");
        const string dirtyAtom = "<feed xmlns=\"http://www.w3.org/2005/Atom\"><entry><link href=\"https://github.com/zheznanohana/nekodrop/releases/tag/v9.9.9\"/></entry><content>bad \u000C char</content></feed>";
        var (_, atomTag, _) = Updater.BestTagFromAtom(dirtyAtom);
        Check("dirty atom still yields its tag", atomTag == "v9.9.9");
        const string tagPage = "<a href=\"/zheznanohana/nekodrop/releases/tag/v9.9.9\">x</a><a href=\"/zheznanohana/nekodrop/releases/tag/v1.0.0\">";
        var (_, pageTag, _) = Updater.BestTagFromPage(tagPage);
        Check("releases page yields the newest tag", pageTag == "v9.9.9");

        Console.WriteLine(failed == 0 ? "update-selftest: OK" : $"update-selftest: {failed} failed");
        return failed;
    }
}

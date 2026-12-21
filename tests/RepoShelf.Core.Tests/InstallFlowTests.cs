// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using Microsoft.Win32;
using RepoShelf.Core.Apps;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.GitHub;
using RepoShelf.Core.Install;
using RepoShelf.Core.Net;
using RepoShelf.Core.Releases;
using RepoShelf.Core.Settings;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.Tests;

/// <summary>Answers every question with a fixed value and remembers the prompts.</summary>
internal sealed class ScriptedUi(bool answer) : IInstallUi
{
    public List<string> Asked { get; } = [];

    public Task<bool> ConfirmCloseAsync(string appName, CancellationToken ct)
    {
        Asked.Add("close");
        return Task.FromResult(answer);
    }

    public Task<bool> ConfirmAsync(ConfirmKind kind, string detail, CancellationToken ct)
    {
        Asked.Add(kind.ToString());
        return Task.FromResult(answer);
    }

    public void WindowsPromptComing(bool administrator) => Asked.Add("windows-prompt");
}

/// <summary>
/// The full install/update flow against a simulated GitHub: portable package, checksum, repository identity,
/// catalog signer expectation, shortcuts and the Settings → Apps entry (in a test registry path).
/// </summary>
[Collection("registry")]
public sealed class InstallFlowTests : IDisposable
{
    private const string Owner = "acme";
    private const string Repo = "tool";
    private const long RepoId = 4242;
    private readonly TempDir _dir = new();
    private readonly AppPaths _paths;
    private readonly FakeHttp _fake = new();

    public InstallFlowTests()
    {
        _paths = new AppPaths(_dir.Sub("data"), _dir.Sub("apps"), _dir.Sub("start"), _dir.Sub("desktop"), @"Software\RepoShelfWindowsTest\Uninstall-" + Guid.NewGuid().ToString("N")[..8]);
        _paths.EnsureCreated();
        RepoJson(RepoId, $"{Owner}/{Repo}");
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_paths.UninstallRegistryPath, throwOnMissingSubKey: false);
        _dir.Dispose();
    }

    private void RepoJson(long id, string fullName) => _fake.Json($"https://api.github.com/repos/{Owner}/{Repo}",
        $$"""{"id":{{id}},"full_name":"{{fullName}}","html_url":"https://github.com/{{fullName}}","description":"A tool","owner":{"login":"{{Owner}}","type":"User"},"archived":false}""");

    private (GitHubRelease Release, byte[] Zip) Release(long id, string tag, string exeContent, bool withDigest = true, string? digestOverride = null, params (string, string)[] extra)
    {
        var files = new List<(string, string)> { ("Tool-1/tool.exe", exeContent), ("Tool-1/config.ini", "default") };
        files.AddRange(extra);
        var zip = Zips.Make(files.ToArray());
        var name = $"tool-{tag}-x64.zip";
        var url = $"https://github.com/{Owner}/{Repo}/releases/download/{tag}/{name}";
        _fake.Bytes(url, zip);
        var sha = withDigest ? digestOverride ?? Hashing.Sha256Hex(zip) : null;
        var asset = new GitHubAsset(id * 10, name, zip.Length, sha, new Uri(url), "application/zip", null);
        return (new GitHubRelease(id, tag, tag, "notes", false, false, new DateTimeOffset(2026, 12, (int)id, 0, 0, 0, TimeSpan.Zero), "", [asset]), zip);
    }

    private (InstallCoordinator Coordinator, AppStore Apps, HistoryStore History) Make()
    {
        var http = new SecureHttp(_fake);
        var github = new GitHubClient(http, _paths.HttpCacheDir);
        var apps = new AppStore(_paths.DataDir);
        var history = new HistoryStore(_paths.DataDir);
        var settings = new SettingsStore(_paths.DataDir);
        return (new InstallCoordinator(_paths, github, http, apps, history, settings, @"C:\fake\RepoShelf.exe"), apps, history);
    }

    private static InstallPlan Plan(GitHubRelease release, TrackedApp? existing, CatalogApp? catalog = null, long? repoId = RepoId) =>
        new("acme-tool", "Tool", Owner, Repo, repoId, catalog, existing, release, AssetClassifier.Classify(release.Assets[0])!, IsOwnSource: catalog is null);

    [Fact]
    public async Task InstallThenUpdateKeepsSettingsAndRecordsEverything()
    {
        var (coordinator, apps, history) = Make();
        var (r1, _) = Release(1, "v1.0", "tool v1");
        var outcome = await coordinator.InstallAsync(Plan(r1, null), new ScriptedUi(true), null, CancellationToken.None);
        var success = Assert.IsType<InstallOutcome.Success>(outcome);
        var installed = success.App.Installed!;
        Assert.Equal(InstallType.Portable, installed.Type);
        Assert.Equal("tool.exe", installed.MainExecutable);
        Assert.Equal("1.0", installed.Version);
        Assert.Contains("unsigned", success.Notes);
        var appDir = Path.Combine(_paths.AppsDir, "acme-tool");
        Assert.Equal("tool v1", File.ReadAllText(Path.Combine(appDir, "tool.exe")));
        Assert.True(File.Exists(Path.Combine(_paths.StartMenuDir, "Tool.lnk")));
        Assert.True(File.Exists(Path.Combine(_paths.DesktopDir, "Tool.lnk")));
        using (var key = Registry.CurrentUser.OpenSubKey($@"{_paths.UninstallRegistryPath}\RepoShelf.Windows.acme-tool"))
        {
            Assert.NotNull(key);
            Assert.Equal("1.0", key!.GetValue("DisplayVersion"));
            Assert.Equal("\"C:\\fake\\RepoShelf.exe\" --uninstall acme-tool", key.GetValue("UninstallString"));
        }
        Assert.Empty(Directory.GetFiles(_paths.DownloadsDir));

        File.WriteAllText(Path.Combine(appDir, "config.ini"), "my settings");
        var (r2, _) = Release(2, "v1.1", "tool v2");
        var existing = apps.Get("acme-tool")!;
        Assert.IsType<InstallOutcome.Success>(await coordinator.InstallAsync(Plan(r2, existing), new ScriptedUi(true), null, CancellationToken.None));
        Assert.Equal("tool v2", File.ReadAllText(Path.Combine(appDir, "tool.exe")));
        Assert.Equal("my settings", File.ReadAllText(Path.Combine(appDir, "config.ini")));
        Assert.Equal("1.1", apps.Get("acme-tool")!.Installed!.Version);
        Assert.Equal([HistoryKind.Updated, HistoryKind.Installed], history.All.Select(h => h.Kind));
    }

    [Fact]
    public async Task ChecksumMismatchBlocksAndInstallsNothing()
    {
        var (coordinator, apps, _) = Make();
        var (r1, _) = Release(1, "v1.0", "tool v1", digestOverride: new string('a', 64));
        var outcome = await coordinator.InstallAsync(Plan(r1, null), new ScriptedUi(true), null, CancellationToken.None);
        Assert.Equal(Apps.WarningKind.ChecksumMismatch, Assert.IsType<InstallOutcome.Blocked>(outcome).Reason);
        Assert.False(Directory.Exists(Path.Combine(_paths.AppsDir, "acme-tool")) && Directory.EnumerateFiles(Path.Combine(_paths.AppsDir, "acme-tool")).Any());
        Assert.Null(apps.Get("acme-tool"));
    }

    [Fact]
    public async Task PublishedChecksumFileIsCheckedToo()
    {
        var (coordinator, _, _) = Make();
        var (r1, _) = Release(1, "v1.0", "tool v1");
        var sums = Encoding.UTF8.GetBytes($"{new string('b', 64)}  {r1.Assets[0].Name}\n");
        var sumUrl = $"https://github.com/{Owner}/{Repo}/releases/download/v1.0/SHA256SUMS";
        _fake.Bytes(sumUrl, sums);
        var release = r1 with { Assets = [.. r1.Assets, new GitHubAsset(99, "SHA256SUMS", sums.Length, null, new Uri(sumUrl), null, null)] };
        var outcome = await coordinator.InstallAsync(Plan(release, null), new ScriptedUi(true), null, CancellationToken.None);
        Assert.Equal(Apps.WarningKind.ChecksumMismatch, Assert.IsType<InstallOutcome.Blocked>(outcome).Reason);
    }

    [Fact]
    public async Task ReplacedRepositoryIsBlocked()
    {
        RepoJson(9999, $"{Owner}/{Repo}"); // someone recreated the repository under the same name
        var (coordinator, _, _) = Make();
        var (r1, _) = Release(1, "v1.0", "tool v1");
        var outcome = await coordinator.InstallAsync(Plan(r1, null), new ScriptedUi(true), null, CancellationToken.None);
        Assert.Equal(Apps.WarningKind.RepositoryReplaced, Assert.IsType<InstallOutcome.Blocked>(outcome).Reason);
    }

    [Fact]
    public async Task CatalogSignerExpectationBlocksUnsignedProgram()
    {
        var (coordinator, _, _) = Make();
        var catalog = Assert.IsType<CatalogParseResult.Parsed>(CatalogParser.Parse(CatalogJson.Simple(1,
            CatalogJson.Entry("acme-tool", $"{Owner}/{Repo}", ""","signers":[{"cn":"Acme"}]""")))).Catalog.Apps[0];
        var (r1, _) = Release(1, "v1.0", "tool v1");
        var outcome = await coordinator.InstallAsync(Plan(r1, null, catalog), new ScriptedUi(true), null, CancellationToken.None);
        Assert.Equal(Apps.WarningKind.CatalogSignerMismatch, Assert.IsType<InstallOutcome.Blocked>(outcome).Reason);
    }

    [Fact]
    public async Task DowngradeNeedsConfirmation()
    {
        var (coordinator, apps, _) = Make();
        var (r2, _) = Release(2, "v2.0", "tool v2");
        Assert.IsType<InstallOutcome.Success>(await coordinator.InstallAsync(Plan(r2, null), new ScriptedUi(true), null, CancellationToken.None));
        var (r1, _) = Release(1, "v1.0", "tool v1");
        var ui = new ScriptedUi(false);
        Assert.IsType<InstallOutcome.Cancelled>(await coordinator.InstallAsync(Plan(r1, apps.Get("acme-tool")), ui, null, CancellationToken.None));
        Assert.Contains("Downgrade", ui.Asked);
        Assert.Equal("2.0", apps.Get("acme-tool")!.Installed!.Version);
    }

    [Fact]
    public async Task UninstallRemovesFilesShortcutsAndEntry()
    {
        var (coordinator, apps, history) = Make();
        var (r1, _) = Release(1, "v1.0", "tool v1");
        Assert.IsType<InstallOutcome.Success>(await coordinator.InstallAsync(Plan(r1, null), new ScriptedUi(true), null, CancellationToken.None));
        var app = apps.Get("acme-tool")!;
        Assert.IsType<InstallOutcome.Success>(await coordinator.UninstallAsync(app, removeUserData: false, new ScriptedUi(true), CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(_paths.AppsDir, "acme-tool", "tool.exe")));
        Assert.False(File.Exists(Path.Combine(_paths.StartMenuDir, "Tool.lnk")));
        Assert.False(File.Exists(Path.Combine(_paths.DesktopDir, "Tool.lnk")));
        Assert.Null(Registry.CurrentUser.OpenSubKey($@"{_paths.UninstallRegistryPath}\RepoShelf.Windows.acme-tool"));
        // An own source stays on the list after uninstalling (it can be installed again).
        Assert.NotNull(apps.Get("acme-tool"));
        Assert.Null(apps.Get("acme-tool")!.Installed);
        Assert.Equal(HistoryKind.Uninstalled, history.All[0].Kind);
    }

    [Fact]
    public async Task UpdateCheckerFindsTheNewRelease()
    {
        var (coordinator, apps, _) = Make();
        var (r1, _) = Release(1, "v1.0", "tool v1");
        Assert.IsType<InstallOutcome.Success>(await coordinator.InstallAsync(Plan(r1, null), new ScriptedUi(true), null, CancellationToken.None));
        _fake.Json($"https://api.github.com/repos/{Owner}/{Repo}/releases?per_page=15", $$"""
            [{"id":2,"tag_name":"v1.1","draft":false,"prerelease":false,"published_at":"2026-12-02T00:00:00Z","html_url":"",
              "assets":[{"id":20,"name":"tool-v1.1-x64.zip","size":100,"digest":"sha256:{{new string('c', 64)}}","state":"uploaded",
                         "browser_download_url":"https://github.com/acme/tool/releases/download/v1.1/tool-v1.1-x64.zip"}]},
             {"id":1,"tag_name":"v1.0","draft":false,"prerelease":false,"published_at":"2026-12-01T00:00:00Z","html_url":"","assets":[]}]
            """, etag: "\"e1\"");
        var http = new SecureHttp(_fake);
        var checker = new UpdateChecker(new GitHubClient(http, _paths.HttpCacheDir), apps, new HistoryStore(_paths.DataDir), new SettingsStore(_paths.DataDir), () => null);
        var summary = await checker.CheckAllAsync(null, CancellationToken.None);
        Assert.Equal(1, summary.Updates);
        Assert.True(apps.Get("acme-tool")!.UpdateAvailable);
        Assert.Equal(new string('c', 64), (await new GitHubClient(http, _paths.HttpCacheDir).GetReleasesAsync(Owner, Repo, 15, CancellationToken.None))[0].Assets[0].Sha256);
    }
}

public class SecureHttpTests
{
    [Fact]
    public async Task RedirectToAnotherHostIsBlocked()
    {
        var fake = new FakeHttp().Redirect("https://github.com/a/b/releases/download/v1/x.zip", "https://evil.example/x.zip");
        using var http = new SecureHttp(fake);
        await Assert.ThrowsAsync<HttpFailureException>(() => http.GetBytesAsync(new Uri("https://github.com/a/b/releases/download/v1/x.zip"), 100, null, CancellationToken.None));
        Assert.DoesNotContain(fake.Requests, r => r.Contains("evil", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RedirectToAllowedHostIsFollowed()
    {
        var fake = new FakeHttp()
            .Redirect("https://github.com/a/b/releases/download/v1/x.zip", "https://release-assets.githubusercontent.com/x")
            .Bytes("https://release-assets.githubusercontent.com/x", [1, 2, 3]);
        using var http = new SecureHttp(fake);
        Assert.Equal([1, 2, 3], await http.GetBytesAsync(new Uri("https://github.com/a/b/releases/download/v1/x.zip"), 100, null, CancellationToken.None));
    }

    [Theory]
    [InlineData("http://github.com/x")]
    [InlineData("https://github.com:8443/x")]
    [InlineData("https://user@github.com/x")]
    [InlineData("https://githubusercontent.com.evil.example/x")]
    public void OnlyHttpsToKnownHosts(string url) => Assert.False(SecureHttp.IsAllowed(new Uri(url)));

    [Fact]
    public async Task SizeLimitIsEnforced()
    {
        var fake = new FakeHttp().Bytes("https://raw.githubusercontent.com/x", new byte[1000]);
        using var http = new SecureHttp(fake);
        await Assert.ThrowsAsync<HttpFailureException>(() => http.GetBytesAsync(new Uri("https://raw.githubusercontent.com/x"), 999, null, CancellationToken.None));
    }
}

public class ImportExportTests
{
    [Fact]
    public void RoundTripAddsAppsAsFollowedOnly()
    {
        using var dir = new TempDir();
        var source = new AppStore(dir.Sub("a"));
        source.Update("gh.o.r", _ => new TrackedApp { Key = "gh.o.r", Owner = "o", Repository = "r", Name = "R", IsOwnSource = true, Favorite = true, Installed = new InstalledInfo { Tag = "v1" } });
        var bytes = ImportExport.Export(source.All);
        Assert.DoesNotContain("signer", Encoding.UTF8.GetString(bytes), StringComparison.OrdinalIgnoreCase);
        var target = new AppStore(dir.Sub("b"));
        var result = ImportExport.Import(bytes, target, null);
        Assert.Equal(1, result.Added);
        var app = target.Get("gh.o.r")!;
        Assert.True(app.Favorite);
        Assert.Null(app.Installed);
        Assert.Equal(1, ImportExport.Import(bytes, target, null).AlreadyPresent);
    }

    [Fact]
    public void RejectsForeignFiles() =>
        Assert.Throws<InvalidDataException>(() => ImportExport.Import("""{"format":"other","version":1,"apps":[]}"""u8.ToArray(), new AppStore(new TempDir().Path), null));
}

[CollectionDefinition("registry", DisableParallelization = true)]
public class RegistryCollection;

// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using RepoShelf.Core;
using RepoShelf.Core.Apps;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.GitHub;
using RepoShelf.Core.Install;
using RepoShelf.Core.Net;
using RepoShelf.Core.Releases;
using RepoShelf.Core.SelfUpdate;
using RepoShelf.Core.Settings;

namespace RepoShelf.App;

/// <summary>All long-lived services of one RepoShelf process.</summary>
public sealed class Services : IDisposable
{
    public Services(AppPaths paths)
    {
        Paths = paths;
        paths.EnsureCreated();
        Http = new SecureHttp();
        GitHub = new GitHubClient(Http, paths.HttpCacheDir);
        Settings = new SettingsStore(paths.DataDir);
        Apps = new AppStore(paths.DataDir);
        History = new HistoryStore(paths.DataDir);
        Catalog = new CatalogStore(paths.DataDir);
        Catalog.Load();
        Icons = new IconService(Http, paths.IconCacheDir);
        var selfExe = Core.Platform.SelfInstall.IsInstalled ? AppPaths.SelfInstallExe : Environment.ProcessPath ?? "RepoShelf.exe";
        Installer = new InstallCoordinator(paths, GitHub, Http, Apps, History, Settings, selfExe);
        Checker = new UpdateChecker(GitHub, Apps, History, Settings, () => Catalog.Current);
        SelfUpdater = new SelfUpdater(GitHub, Http);
    }

    public AppPaths Paths { get; }

    public SecureHttp Http { get; }

    public GitHubClient GitHub { get; }

    public SettingsStore Settings { get; }

    public AppStore Apps { get; }

    public HistoryStore History { get; }

    public CatalogStore Catalog { get; }

    public IconService Icons { get; }

    public InstallCoordinator Installer { get; }

    public UpdateChecker Checker { get; }

    public SelfUpdater SelfUpdater { get; }

    public CatalogApp? CatalogEntry(string? id) => id is null ? null : Catalog.Current?.Apps.FirstOrDefault(a => a.Id == id);

    /// <summary>The newest installable release of an app and its best file.</summary>
    public async Task<(GitHubRelease Release, AssetCandidate Asset, IReadOnlyList<GitHubRelease> All)?> LatestAsync(
        string owner, string repo, CatalogApp? entry, TrackedApp? tracked, CancellationToken ct)
    {
        var releases = await GitHub.GetReleasesAsync(owner, repo, 15, ct);
        var s = Settings.Current;
        var effective = entry ?? (tracked is null ? null : UpdateChecker.OwnSourceEntry(tracked));
        var latest = ReleasePicker.Latest(releases, effective, tracked?.Rules.IncludePrereleases ?? s.IncludePrereleases,
            TimeSpan.FromDays(s.ReleaseDelayDays), DateTimeOffset.UtcNow, AssetClassifier.MachineArch);
        return latest is { } l ? (l.Release, l.Asset, releases) : null;
    }

    /// <summary>Builds the plan behind the big button.</summary>
    public InstallPlan Plan(string key, string name, string owner, string repo, CatalogApp? entry, GitHubRelease release, AssetCandidate asset)
    {
        var tracked = Apps.Get(key);
        return new InstallPlan(key, name, owner, repo, tracked?.RepositoryId ?? entry?.RepositoryId, entry, tracked, release, asset, entry is null);
    }

    public void Dispose() => Http.Dispose();
}

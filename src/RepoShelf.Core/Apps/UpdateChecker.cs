// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using RepoShelf.Core.Catalog;
using RepoShelf.Core.GitHub;
using RepoShelf.Core.Releases;
using RepoShelf.Core.Settings;

namespace RepoShelf.Core.Apps;

public sealed record CheckSummary(int Checked, int Updates, int Failed, bool StoppedByRateLimit, DateTimeOffset? RateLimitReset);

/// <summary>
/// Looks for new releases of the monitored apps. Uses the ETag cache, so unchanged repositories do not use up the
/// hourly GitHub limit; stops early (and says so) when the limit is reached.
/// </summary>
public sealed class UpdateChecker
{
    private readonly GitHubClient _github;
    private readonly AppStore _apps;
    private readonly HistoryStore _history;
    private readonly SettingsStore _settings;
    private readonly Func<AppCatalog?> _catalog;
    private readonly Func<DateTimeOffset> _clock;

    public UpdateChecker(GitHubClient github, AppStore apps, HistoryStore history, SettingsStore settings, Func<AppCatalog?> catalog, Func<DateTimeOffset>? clock = null)
    {
        _github = github;
        _apps = apps;
        _history = history;
        _settings = settings;
        _catalog = catalog;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<CheckSummary> CheckAllAsync(IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var apps = _apps.All.Where(a => a.Monitored && (a.IsInstalled || a.IsOwnSource || a.Favorite)).ToList();
        int done = 0, updates = 0, failed = 0;
        foreach (var app in apps)
        {
            ct.ThrowIfCancellationRequested();
            if (_github.IsRateLimited(reserve: 1))
            {
                return new CheckSummary(done, updates, failed, true, _github.RateLimit.ResetAt);
            }
            var result = await CheckOneAsync(app.Key, ct).ConfigureAwait(false);
            if (result is null)
            {
                failed++;
            }
            else if (result.UpdateAvailable)
            {
                updates++;
            }
            done++;
            progress?.Report((done, apps.Count));
        }
        return new CheckSummary(done, updates, failed, false, null);
    }

    /// <summary>Checks one app; returns the updated app, or <c>null</c> if the check failed.</summary>
    public async Task<TrackedApp?> CheckOneAsync(string key, CancellationToken ct)
    {
        var app = _apps.Get(key);
        if (app is null)
        {
            return null;
        }
        var catalogEntry = app.CatalogId is null ? null : _catalog()?.Apps.FirstOrDefault(a => a.Id == app.CatalogId);
        var now = _clock();
        try
        {
            var repo = await _github.GetRepositoryAsync(app.Owner, app.Repository, ct).ConfigureAwait(false);
            var expectedId = app.RepositoryId ?? catalogEntry?.RepositoryId;
            if (expectedId is long id && repo.Id != id)
            {
                // Someone else's repository under the same name: never update from it.
                return _apps.Update(key, a =>
                {
                    a!.SetWarning(WarningKind.RepositoryReplaced, WarningLevel.Critical, now, repo.FullName);
                    a.LastChecked = now;
                    a.LastError = null;
                    return a;
                });
            }
            var moved = !string.Equals(repo.FullName, app.RepositoryPath, StringComparison.Ordinal);
            var ownerChanged = !string.Equals(repo.Owner, app.Owner, StringComparison.OrdinalIgnoreCase);
            var releases = await _github.GetReleasesAsync(repo.Owner, repo.Name, 15, ct).ConfigureAwait(false);
            var settings = _settings.Current;
            var prereleases = app.Rules.IncludePrereleases ?? settings.IncludePrereleases;
            var entry = catalogEntry ?? OwnSourceEntry(app);
            var latest = ReleasePicker.Latest(releases, entry, prereleases, TimeSpan.FromDays(settings.ReleaseDelayDays), now, AssetClassifier.MachineArch);
            var wasUpdate = app.UpdateAvailable;
            var updated = _apps.Update(key, a =>
            {
                a!.RepositoryId ??= repo.Id;
                if (moved)
                {
                    a.Owner = repo.Owner;
                    a.Repository = repo.Name;
                    a.SetWarning(ownerChanged ? WarningKind.OwnerChanged : WarningKind.RepositoryMoved,
                        ownerChanged ? WarningLevel.Warning : WarningLevel.Info, now, repo.FullName);
                }
                if (repo.Archived)
                {
                    a.SetWarning(WarningKind.RepositoryArchived, WarningLevel.Info, now);
                }
                else
                {
                    a.ClearWarning(WarningKind.RepositoryArchived);
                }
                a.ClearWarning(WarningKind.RepositoryMissing);
                a.Latest = latest is { } l
                    ? new LatestRelease(l.Release.Id, l.Release.TagName, ReleaseVersion.TryParse(l.Release.TagName)?.ToString(),
                        l.Release.PublishedAt, l.Asset.Asset.Name, l.Asset.Asset.Size, l.Release.Prerelease)
                    : null;
                a.LastChecked = now;
                a.LastError = null;
                return a;
            });
            if (!wasUpdate && updated.UpdateAvailable)
            {
                _history.Add(new HistoryEntry(now, HistoryKind.UpdateFound, key, updated.Name, updated.Installed?.Version, updated.Latest?.Version ?? updated.Latest?.Tag, null));
            }
            return updated;
        }
        catch (GitHubNotFoundException)
        {
            return _apps.Update(key, a =>
            {
                a!.SetWarning(WarningKind.RepositoryMissing, WarningLevel.Warning, now);
                a.LastChecked = now;
                return a;
            });
        }
        catch (Exception e) when (e is GitHubException or HttpRequestException or Net.HttpFailureException or IOException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }
            _apps.Update(key, a =>
            {
                a!.LastError = e is GitHubRateLimitException ? "rate-limit" : "network";
                return a;
            });
            return null;
        }
    }

    /// <summary>A catalog-like entry for a repository the user added (the user's file pattern, nothing else).</summary>
    public static CatalogApp? OwnSourceEntry(TrackedApp app) => app.Rules.AssetFilter is null
        ? null
        : new CatalogApp(app.Key, app.Name, app.Owner, app.Repository, app.RepositoryId, new Dictionary<string, string>(), [], "other",
            app.Rules.AssetFilter, null, null, [], [], null);
}

// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text.Json;
using RepoShelf.App.Localization;
using RepoShelf.Core.Apps;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.Install;
using RepoShelf.Core.Platform;
using RepoShelf.Core.Util;

namespace RepoShelf.App;

/// <summary>
/// The scheduled background run (no window): catalog refresh, update check, automatic installation where no window
/// is needed (if the user turned it on), RepoShelf's own update (if turned on), and one notification.
/// </summary>
public static class BackgroundCheck
{
    public static async Task RunAsync(Services s)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(50));
        var ct = timeout.Token;
        var settings = s.Settings.Current;
        try
        {
            if (s.Catalog.LastRefreshAttempt is not DateTimeOffset last || DateTimeOffset.UtcNow - last > TimeSpan.FromHours(12))
            {
                await s.Catalog.RefreshAsync(s.Http, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
        s.Installer.RefreshInstalledState();
        await s.Checker.CheckAllAsync(null, ct);

        var updated = new List<string>();
        foreach (var app in s.Apps.All.Where(a => a.UpdateAvailable && a.Monitored && !a.HasCriticalWarning))
        {
            if (!(app.Rules.AutoUpdate ?? settings.AutoInstall) || s.GitHub.IsRateLimited(2))
            {
                continue;
            }
            var entry = s.CatalogEntry(app.CatalogId);
            try
            {
                var latest = await s.LatestAsync(app.Owner, app.Repository, entry, app, ct);
                // Only types that never show a window; anything else waits for the user's button.
                if (latest is not { } l || l.Asset.Type is not (InstallType.Portable or InstallType.Msix))
                {
                    continue;
                }
                var outcome = await s.Installer.InstallAsync(s.Plan(app.Key, app.Name, app.Owner, app.Repository, entry, l.Release, l.Asset), new SilentInstallUi(), null, ct);
                if (outcome is InstallOutcome.Success)
                {
                    updated.Add(app.Name);
                }
            }
            catch (Exception e) when (e is Core.GitHub.GitHubException or HttpRequestException or Core.Net.HttpFailureException or IOException)
            {
            }
        }

        if (settings.SelfUpdate == true && SelfInstall.IsRunningInstalled)
        {
            try
            {
                if (await s.SelfUpdater.CheckAsync(ct) is { } offer
                    && await s.SelfUpdater.ApplyAsync(offer, s.Paths.DownloadsDir, null, startNew: false, ct))
                {
                    s.History.Add(new HistoryEntry(DateTimeOffset.UtcNow, HistoryKind.SelfUpdated, null, "RepoShelf Windows",
                        Core.SelfUpdate.SelfUpdater.CurrentVersion.ToString(), offer.Manifest.Version, null));
                }
            }
            catch (Exception e) when (e is Core.GitHub.GitHubException or HttpRequestException or Core.Net.HttpFailureException or IOException or UnauthorizedAccessException)
            {
            }
        }

        if (!settings.Notifications)
        {
            return;
        }
        if (updated.Count > 0)
        {
            Notifications.Show("updated", Loc.Get("Toast_UpdatedTitle"), Loc.F("Toast_UpdatedBody", updated.Count, string.Join(", ", updated.Take(3))),
                "updates", Loc.Get("Toast_Open"));
        }
        var pending = s.Apps.All.Where(a => a.UpdateAvailable && a.Monitored && a.Rules.Notify != false).ToList();
        if (pending.Count > 0 && IsNew(s, pending))
        {
            Notifications.Show("updates", Loc.Get("Toast_UpdatesTitle"), Loc.F("Toast_UpdatesBody", pending.Count, string.Join(", ", pending.Take(3).Select(a => a.Name))),
                "updates", Loc.Get("Toast_Open"));
        }
        foreach (var app in s.Apps.All.Where(a => a.HasCriticalWarning && a.IsInstalled))
        {
            if (IsNew(s, [app], "warn-" + app.Key))
            {
                Notifications.Show("warn-" + app.Key, Loc.F("Toast_WarningTitle", app.Name), Loc.Get("Toast_WarningBody"), "app/" + app.Key, Loc.Get("Toast_Open"));
            }
        }
    }

    /// <summary>The same updates are announced only once.</summary>
    private static bool IsNew(Services s, IReadOnlyList<TrackedApp> apps, string topic = "updates")
    {
        var path = Path.Combine(s.Paths.DataDir, "notified.json");
        var seen = AtomicFile.ReadJson<Dictionary<string, string>>(path, JsonSerializerOptions.Default) ?? [];
        var fingerprint = string.Join(',', apps.Select(a => $"{a.Key}:{a.Latest?.ReleaseId}:{a.Warnings.Count}").Order(StringComparer.Ordinal));
        if (seen.TryGetValue(topic, out var old) && old == fingerprint)
        {
            return false;
        }
        seen[topic] = fingerprint;
        AtomicFile.WriteJson(path, seen, JsonSerializerOptions.Default);
        return true;
    }
}

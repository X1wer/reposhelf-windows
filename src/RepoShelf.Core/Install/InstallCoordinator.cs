// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using RepoShelf.Core.Apps;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.GitHub;
using RepoShelf.Core.Net;
using RepoShelf.Core.Platform;
using RepoShelf.Core.Releases;
using RepoShelf.Core.Security;
using RepoShelf.Core.Settings;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.Install;

public enum InstallPhase
{
    CheckingSource,
    Downloading,
    Verifying,
    Unpacking,
    WaitingForApp,
    WaitingForWindows,
    Installing,
    Finishing,
}

public sealed record InstallProgress(InstallPhase Phase, double? Fraction);

public enum ConfirmKind
{
    /// <summary>The chosen release is older than the installed one.</summary>
    Downgrade,
    /// <summary>The installer opens its own wizard (unknown installer type).</summary>
    InstallerWizard,
    /// <summary>The user's own folder for this app already has files RepoShelf did not install.</summary>
    ExistingFolder,
}

/// <summary>What the installation needs from the person (the background check answers "no" to all of these).</summary>
public interface IInstallUi
{
    /// <summary>The app is running; may RepoShelf ask it to close? (Its unsaved work is not lost: it is never killed.)</summary>
    Task<bool> ConfirmCloseAsync(string appName, CancellationToken ct);

    Task<bool> ConfirmAsync(ConfirmKind kind, string detail, CancellationToken ct);

    /// <summary>Windows is about to show a window (administrator prompt or the installer's wizard).</summary>
    void WindowsPromptComing(bool administrator);

    /// <summary>False in the background: an installation that would show any window is not started.</summary>
    bool AllowsWindows => true;
}

/// <summary>An install or update the user can start with one press.</summary>
public sealed record InstallPlan(
    string Key,
    string Name,
    string Owner,
    string Repository,
    long? RepositoryId,
    CatalogApp? Catalog,
    TrackedApp? Existing,
    GitHubRelease Release,
    AssetCandidate Asset,
    bool IsOwnSource)
{
    public bool IsUpdate => Existing?.Installed is not null;

    public bool IsDowngrade => UpdateDecision.IsDowngrade(Existing?.Installed, Release.TagName);
}

public abstract record InstallOutcome
{
    public sealed record Success(TrackedApp App, bool RestartNeeded, IReadOnlyList<string> Notes) : InstallOutcome;

    /// <summary>Stopped by a security check; never overridable from the button.</summary>
    public sealed record Blocked(WarningKind Reason, string? Detail) : InstallOutcome;

    public sealed record Failed(string Message) : InstallOutcome;

    public sealed record Cancelled : InstallOutcome;
}

/// <summary>
/// The whole installation of one release file, behind the single "Install" / "Update" button:
/// repository identity → download → size and SHA-256 → package checks → signature → install → record.
/// </summary>
public sealed class InstallCoordinator
{
    private readonly AppPaths _paths;
    private readonly GitHubClient _github;
    private readonly SecureHttp _http;
    private readonly AppStore _apps;
    private readonly HistoryStore _history;
    private readonly SettingsStore _settings;
    private readonly Downloader _downloader;
    private readonly PortableInstaller _portable;
    private readonly UninstallRegistry _arp;
    private readonly string _selfExe;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public InstallCoordinator(AppPaths paths, GitHubClient github, SecureHttp http, AppStore apps, HistoryStore history, SettingsStore settings, string selfExe)
    {
        _paths = paths;
        _github = github;
        _http = http;
        _apps = apps;
        _history = history;
        _settings = settings;
        _selfExe = selfExe;
        _downloader = new Downloader(http, paths.DownloadsDir);
        _portable = new PortableInstaller(paths.AppsDir, paths.BackupsDir);
        _arp = new UninstallRegistry(paths.UninstallRegistryPath);
    }

    public PortableInstaller Portable => _portable;

    /// <summary>The key of an app the user added by repository ("gh.owner.repo", folder-safe).</summary>
    public static string OwnSourceKey(string owner, string repo)
    {
        var raw = $"gh.{owner}.{repo}".ToLowerInvariant();
        var clean = new string(raw.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-').ToArray());
        return clean.Length > 64 ? clean[..64] : clean;
    }

    public async Task<InstallOutcome> InstallAsync(InstallPlan plan, IInstallUi ui, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false); // one installation at a time
        }
        string? downloaded = null;
        string? staging = null;
        var notes = new List<string>();
        try
        {
            // 1. Repository identity: the name must still belong to the pinned repository.
            progress?.Report(new InstallProgress(InstallPhase.CheckingSource, null));
            var expectedId = plan.Existing?.RepositoryId ?? plan.RepositoryId;
            GitHubRepository repo;
            try
            {
                repo = await _github.GetRepositoryAsync(plan.Owner, plan.Repository, ct).ConfigureAwait(false);
            }
            catch (GitHubNotFoundException)
            {
                RecordWarning(plan, WarningKind.RepositoryMissing, WarningLevel.Warning, plan.Owner + "/" + plan.Repository);
                return new InstallOutcome.Failed("The repository is no longer available on GitHub.");
            }
            if (expectedId is long id && repo.Id != id)
            {
                RecordWarning(plan, WarningKind.RepositoryReplaced, WarningLevel.Critical, $"{repo.Id} ≠ {id}");
                Log(plan, HistoryKind.Blocked, null, "repository replaced");
                return new InstallOutcome.Blocked(WarningKind.RepositoryReplaced, null);
            }

            // 2. Download.
            progress?.Report(new InstallProgress(InstallPhase.Downloading, 0));
            var asset = plan.Asset.Asset;
            var (path, sha) = await _downloader.DownloadAsync(asset,
                new Progress<DownloadProgress>(p => progress?.Report(new InstallProgress(InstallPhase.Downloading, p.Total == 0 ? null : (double)p.Received / p.Total))),
                ct).ConfigureAwait(false);
            downloaded = path;

            // 3. Integrity: GitHub's digest and the published checksum file must both agree when present.
            progress?.Report(new InstallProgress(InstallPhase.Verifying, null));
            var checksumSources = 0;
            if (asset.Sha256 is not null)
            {
                checksumSources++;
                if (!Hashing.HexEquals(asset.Sha256, sha))
                {
                    return BlockChecksum(plan);
                }
            }
            foreach (var sumAsset in ChecksumFiles.For(plan.Release, asset))
            {
                byte[] content;
                try
                {
                    content = await _http.GetBytesAsync(sumAsset.DownloadUrl, ChecksumFiles.MaxBytes, null, ct).ConfigureAwait(false);
                }
                catch (HttpFailureException)
                {
                    continue;
                }
                var listed = ChecksumFiles.Find(content, asset.Name, sumAsset.Name.StartsWith(asset.Name, StringComparison.OrdinalIgnoreCase));
                if (listed is null)
                {
                    continue;
                }
                checksumSources++;
                if (!Hashing.HexEquals(listed, sha))
                {
                    return BlockChecksum(plan);
                }
            }
            if (checksumSources == 0)
            {
                notes.Add("no-checksum");
            }

            // 4. Package checks and the file whose signature identifies the publisher.
            var type = plan.Asset.Type;
            PackageLayout? layout = null;
            ExeInfo? exe = null;
            MsiInfo? msi = null;
            MsixInfo? msix = null;
            string signedFile = path;
            Dictionary<string, string>? manifest = null;
            if (type == InstallType.Exe)
            {
                exe = ExeInstaller.Inspect(path, asset.Name);
                if (exe.Kind == InstallerKind.NotAnInstaller)
                {
                    type = InstallType.Portable; // a stand-alone program
                }
            }
            try
            {
                switch (type)
                {
                    case InstallType.Portable:
                        layout = asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                            ? PortablePackage.SingleExe(path, asset.Name)
                            : PortablePackage.InspectZip(path, plan.Catalog?.Executable, plan.Name, plan.Repository);
                        progress?.Report(new InstallProgress(InstallPhase.Unpacking, 0));
                        staging = _portable.StagingDir(plan.Key);
                        manifest = PortablePackage.Extract(path, layout, staging,
                            new Progress<double>(f => progress?.Report(new InstallProgress(InstallPhase.Unpacking, f))), ct);
                        signedFile = Path.Combine(staging, layout.MainExecutable.Replace('/', '\\'));
                        break;
                    case InstallType.Msi:
                        msi = MsiPackage.Read(path);
                        break;
                    case InstallType.Msix:
                        msix = MsixPackage.Read(path);
                        break;
                }
            }
            catch (PackageException e)
            {
                RecordWarning(plan, WarningKind.DamagedPackage, WarningLevel.Critical, e.Message);
                Log(plan, HistoryKind.Blocked, null, e.Message);
                return new InstallOutcome.Blocked(WarningKind.DamagedPackage, e.Message);
            }

            // 5. Signature (level 1) and signer continuity (level 2).
            progress?.Report(new InstallProgress(InstallPhase.Verifying, null));
            var signature = Authenticode.Verify(signedFile);
            var decision = SignerPolicy.Decide(signature, plan.Catalog, plan.Existing?.Installed?.Signer);
            if (decision.Verdict == SignerVerdict.Block)
            {
                var kind = decision.Reason switch
                {
                    SignerReason.BrokenSignature => WarningKind.SignatureBroken,
                    SignerReason.CatalogMismatch => WarningKind.CatalogSignerMismatch,
                    SignerReason.SignatureRemoved => WarningKind.SignatureRemoved,
                    _ => WarningKind.SignerChanged,
                };
                RecordWarning(plan, kind, WarningLevel.Critical, decision.NewIdentity.Display);
                Log(plan, HistoryKind.Blocked, null, kind.ToString());
                return new InstallOutcome.Blocked(kind, decision.NewIdentity.Display);
            }
            if (msix is not null)
            {
                if (signature.Status != SignatureStatus.Trusted)
                {
                    return new InstallOutcome.Failed("Windows does not trust the package's certificate, so it cannot be installed.");
                }
                var old = plan.Existing?.Installed;
                if (old?.MsixPublisher is not null && (old.MsixPublisher != msix.Publisher || old.MsixName != msix.Name))
                {
                    RecordWarning(plan, WarningKind.SignerChanged, WarningLevel.Critical, msix.Publisher);
                    return new InstallOutcome.Blocked(WarningKind.SignerChanged, msix.Publisher);
                }
            }
            if (decision.Reason == SignerReason.Unsigned)
            {
                notes.Add("unsigned");
            }

            // 6. No silent downgrade.
            if (plan.IsDowngrade && !await ui.ConfirmAsync(ConfirmKind.Downgrade, plan.Release.TagName, ct).ConfigureAwait(false))
            {
                return new InstallOutcome.Cancelled();
            }

            // 7. Install.
            progress?.Report(new InstallProgress(InstallPhase.Installing, null));
            var installed = new InstalledInfo
            {
                Type = type,
                ReleaseId = plan.Release.Id,
                Tag = plan.Release.TagName,
                Version = ReleaseVersion.TryParse(plan.Release.TagName)?.ToString() ?? plan.Release.TagName,
                AssetName = asset.Name,
                AssetSha256 = sha,
                InstalledAt = DateTimeOffset.UtcNow,
                ReleasePublishedAt = plan.Release.PublishedAt,
                Signer = decision.NewIdentity,
            };
            var restart = false;
            switch (type)
            {
                case InstallType.Portable:
                {
                    var result = await CommitPortableAsync(plan, layout!, staging!, manifest!, installed, ui, progress, ct).ConfigureAwait(false);
                    if (result is not null)
                    {
                        return result;
                    }
                    staging = null;
                    break;
                }
                case InstallType.Msi:
                {
                    if (msi!.NeedsElevation && !ui.AllowsWindows)
                    {
                        return new InstallOutcome.Cancelled();
                    }
                    if (msi.NeedsElevation)
                    {
                        progress?.Report(new InstallProgress(InstallPhase.WaitingForWindows, null));
                        ui.WindowsPromptComing(administrator: true);
                    }
                    Directory.CreateDirectory(_paths.LogsDir);
                    var log = Path.Combine(_paths.LogsDir, $"msi-{plan.Key}-{DateTime.UtcNow:yyyyMMddHHmmss}.log");
                    var code = await MsiPackage.InstallAsync(path, msi, log, ct).ConfigureAwait(false);
                    if (code == 1602)
                    {
                        return new InstallOutcome.Cancelled();
                    }
                    if (!MsiPackage.IsSuccess(code))
                    {
                        Log(plan, HistoryKind.Failed, null, "msiexec " + MsiPackage.Describe(code));
                        return new InstallOutcome.Failed("Windows Installer: " + MsiPackage.Describe(code));
                    }
                    restart = code is 3010 or 1641;
                    installed.MsiProductCode = msi.ProductCode;
                    installed.PerMachine = msi.PerMachine;
                    if (msi.ProductCode is not null && MsiPackage.InstalledVersion(msi.ProductCode) is string v)
                    {
                        installed.Version = v;
                    }
                    break;
                }
                case InstallType.Msix:
                {
                    await MsixPackage.InstallAsync(path, new Progress<double>(f => progress?.Report(new InstallProgress(InstallPhase.Installing, f))), ct).ConfigureAwait(false);
                    installed.MsixName = msix!.Name;
                    installed.MsixPublisher = msix.Publisher;
                    installed.Version = msix.Version;
                    break;
                }
                case InstallType.Exe:
                {
                    if (!ui.AllowsWindows)
                    {
                        return new InstallOutcome.Cancelled(); // installer programs only when the user is there
                    }
                    if (exe!.Kind == InstallerKind.Unknown
                        && !await ui.ConfirmAsync(ConfirmKind.InstallerWizard, asset.Name, ct).ConfigureAwait(false))
                    {
                        return new InstallOutcome.Cancelled();
                    }
                    if (exe.ShowsWindow)
                    {
                        progress?.Report(new InstallProgress(InstallPhase.WaitingForWindows, null));
                        ui.WindowsPromptComing(administrator: exe.RequiresAdmin);
                    }
                    var before = UninstallRegistry.Snapshot();
                    var code = await ExeInstaller.RunAsync(path, exe, ct).ConfigureAwait(false);
                    if (code == 1602 || (exe.Kind == InstallerKind.WixBurn && code == 1602))
                    {
                        return new InstallOutcome.Cancelled();
                    }
                    if (code is not (0 or 3010 or 1641))
                    {
                        Log(plan, HistoryKind.Failed, null, $"installer exit code {code}");
                        return new InstallOutcome.Failed($"The installer ended with an error ({code}).");
                    }
                    restart = code is 3010 or 1641;
                    var entry = UninstallRegistry.Changed(before, UninstallRegistry.Snapshot(), plan.Name);
                    installed.ArpReference = entry?.Reference ?? plan.Existing?.Installed?.ArpReference;
                    if (entry?.DisplayVersion is string dv)
                    {
                        installed.Version = TextSafety.Sanitize(dv, 100);
                    }
                    break;
                }
            }

            // 8. Record.
            progress?.Report(new InstallProgress(InstallPhase.Finishing, null));
            var fromVersion = plan.Existing?.Installed?.Version;
            var now = DateTimeOffset.UtcNow;
            var app = _apps.Update(plan.Key, existing =>
            {
                var a = existing ?? new TrackedApp { Key = plan.Key, AddedAt = now };
                a.CatalogId = plan.Catalog?.Id ?? a.CatalogId;
                a.Owner = repo.Owner;
                a.Repository = repo.Name;
                a.RepositoryId = repo.Id;
                a.Name = plan.Name;
                a.IsOwnSource = plan.IsOwnSource;
                a.Installed = installed;
                a.Monitored = true;
                a.SkippedReleaseId = null;
                a.Latest = new LatestRelease(plan.Release.Id, plan.Release.TagName, ReleaseVersion.TryParse(plan.Release.TagName)?.ToString(),
                    plan.Release.PublishedAt, asset.Name, asset.Size, plan.Release.Prerelease);
                foreach (var k in new[] { WarningKind.ChecksumMismatch, WarningKind.DamagedPackage, WarningKind.Downgrade, WarningKind.UninstalledOutside, WarningKind.RepositoryMissing })
                {
                    a.ClearWarning(k);
                }
                if (notes.Contains("unsigned"))
                {
                    a.SetWarning(WarningKind.Unsigned, WarningLevel.Info, now);
                }
                else
                {
                    a.ClearWarning(WarningKind.Unsigned);
                }
                if (notes.Contains("no-checksum"))
                {
                    a.SetWarning(WarningKind.NoChecksum, WarningLevel.Info, now);
                }
                else
                {
                    a.ClearWarning(WarningKind.NoChecksum);
                }
                if (decision.Reason == SignerReason.CertificateRenewed)
                {
                    notes.Add("certificate-renewed");
                }
                return a;
            });
            _history.Add(new HistoryEntry(now, plan.IsUpdate ? HistoryKind.Updated : HistoryKind.Installed, plan.Key, plan.Name,
                fromVersion, installed.Version, asset.Name));
            return new InstallOutcome.Success(app, restart, notes);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new InstallOutcome.Cancelled();
        }
        catch (GitHubRateLimitException)
        {
            return new InstallOutcome.Failed("rate-limit");
        }
        catch (Exception e) when (e is DownloadException or HttpFailureException or HttpRequestException or GitHubException or PackageException or IOException or UnauthorizedAccessException)
        {
            Log(plan, HistoryKind.Failed, null, e.Message);
            return new InstallOutcome.Failed(e.Message);
        }
        finally
        {
            if (downloaded is not null)
            {
                _downloader.DeleteQuietly(downloaded);
            }
            if (staging is not null)
            {
                PortableInstaller.TryDeleteDirectory(staging);
            }
            _gate.Release();
        }
    }

    private async Task<InstallOutcome?> CommitPortableAsync(InstallPlan plan, PackageLayout layout, string staging,
        Dictionary<string, string> manifest, InstalledInfo installed, IInstallUi ui, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        var appDir = _portable.AppDir(plan.Key);
        var previous = plan.Existing?.Installed;
        var oldManifest = previous?.Type == InstallType.Portable ? previous.Manifest : null;
        if (oldManifest is null && Directory.Exists(appDir) && Directory.EnumerateFileSystemEntries(appDir).Any()
            && !await ui.ConfirmAsync(ConfirmKind.ExistingFolder, appDir, ct).ConfigureAwait(false))
        {
            return new InstallOutcome.Cancelled();
        }
        var running = RunningApps.InFolder(appDir);
        try
        {
            if (running.Count > 0)
            {
                progress?.Report(new InstallProgress(InstallPhase.WaitingForApp, null));
                if (!await ui.ConfirmCloseAsync(plan.Name, ct).ConfigureAwait(false))
                {
                    return new InstallOutcome.Cancelled();
                }
                if (!await RunningApps.CloseAsync(running, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false))
                {
                    return new InstallOutcome.Failed("app-still-running");
                }
            }
        }
        finally
        {
            foreach (var p in running)
            {
                p.Dispose();
            }
        }
        progress?.Report(new InstallProgress(InstallPhase.Installing, null));
        var commit = _portable.Commit(plan.Key, staging, manifest, oldManifest);
        installed.InstallDir = appDir;
        installed.MainExecutable = layout.MainExecutable;
        installed.Manifest = manifest;
        var exePath = Path.Combine(appDir, layout.MainExecutable.Replace('/', '\\'));
        var fileVersion = System.Diagnostics.FileVersionInfo.GetVersionInfo(exePath);
        if (ReleaseVersion.TryParse(plan.Release.TagName) is null && ReleaseVersion.TryParse(fileVersion.ProductVersion) is ReleaseVersion pv)
        {
            installed.Version = pv.ToString();
        }

        // Start menu shortcut (always) and desktop shortcut (first installation, if enabled).
        var shortcutName = Shell.SafeFileName(plan.Name) + ".lnk";
        var startMenu = Path.Combine(_paths.StartMenuDir, shortcutName);
        Shell.CreateShortcut(startMenu, exePath, null, Path.GetDirectoryName(exePath), plan.Name, exePath, null);
        installed.StartMenuShortcut = startMenu;
        installed.DesktopShortcut = previous?.DesktopShortcut;
        if (previous is null && _settings.Current.DesktopShortcuts)
        {
            var desktop = Path.Combine(_paths.DesktopDir, shortcutName);
            if (!File.Exists(desktop) || Shell.ShortcutTarget(desktop) is string t && t.StartsWith(appDir, StringComparison.OrdinalIgnoreCase))
            {
                Shell.CreateShortcut(desktop, exePath, null, Path.GetDirectoryName(exePath), plan.Name, exePath, null);
                installed.DesktopShortcut = desktop;
            }
        }
        else if (installed.DesktopShortcut is string d && File.Exists(d))
        {
            Shell.CreateShortcut(d, exePath, null, Path.GetDirectoryName(exePath), plan.Name, exePath, null);
        }
        _arp.Register(plan.Key, plan.Name, installed.Version, plan.Owner, appDir, exePath,
            $"\"{_selfExe}\" --uninstall {plan.Key}", $"https://github.com/{plan.Owner}/{plan.Repository}", layout.TotalBytes);
        if (commit.ReplacedUserChanges.Count > 0 && commit.BackupDir is not null)
        {
            _history.Add(new HistoryEntry(DateTimeOffset.UtcNow, HistoryKind.Warning, plan.Key, plan.Name, null, null,
                $"replaced changed files, backup: {commit.BackupDir}"));
        }
        return null;
    }

    public async Task<InstallOutcome> UninstallAsync(TrackedApp app, bool removeUserData, IInstallUi ui, CancellationToken ct)
    {
        var info = app.Installed;
        if (info is null)
        {
            return new InstallOutcome.Failed("not installed");
        }
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            switch (info.Type)
            {
                case InstallType.Portable:
                {
                    var dir = _portable.AppDir(app.Key);
                    var running = RunningApps.InFolder(dir);
                    try
                    {
                        if (running.Count > 0)
                        {
                            if (!await ui.ConfirmCloseAsync(app.Name, ct).ConfigureAwait(false))
                            {
                                return new InstallOutcome.Cancelled();
                            }
                            if (!await RunningApps.CloseAsync(running, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false))
                            {
                                return new InstallOutcome.Failed("app-still-running");
                            }
                        }
                    }
                    finally
                    {
                        foreach (var p in running)
                        {
                            p.Dispose();
                        }
                    }
                    _portable.Uninstall(app.Key, info.Manifest, removeUserData, Shell.SendToRecycleBin);
                    foreach (var lnk in new[] { info.StartMenuShortcut, info.DesktopShortcut })
                    {
                        if (lnk is not null && Shell.ShortcutTarget(lnk) is string target && target.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                        {
                            Shell.DeleteFileQuietly(lnk);
                        }
                    }
                    _arp.Unregister(app.Key);
                    break;
                }
                case InstallType.Msi when info.MsiProductCode is not null:
                {
                    if (info.PerMachine)
                    {
                        ui.WindowsPromptComing(administrator: true);
                    }
                    var code = await MsiPackage.UninstallAsync(info.MsiProductCode, info.PerMachine, ct).ConfigureAwait(false);
                    if (code == 1602)
                    {
                        return new InstallOutcome.Cancelled();
                    }
                    if (!MsiPackage.IsSuccess(code) && code != 1605 /* not installed */)
                    {
                        return new InstallOutcome.Failed("Windows Installer: " + MsiPackage.Describe(code));
                    }
                    break;
                }
                case InstallType.Msix when info.MsixName is not null && info.MsixPublisher is not null:
                    await MsixPackage.UninstallAsync(info.MsixName, info.MsixPublisher).ConfigureAwait(false);
                    break;
                default:
                {
                    var entry = info.ArpReference is null ? null : UninstallRegistry.Find(info.ArpReference);
                    var command = entry?.QuietUninstallString ?? entry?.UninstallString;
                    if (command is not null)
                    {
                        ui.WindowsPromptComing(administrator: entry!.Hive == "HKLM");
                        var code = await ExeInstaller.RunUninstallAsync(command, ct).ConfigureAwait(false);
                        if (code == 1602)
                        {
                            return new InstallOutcome.Cancelled();
                        }
                        if (UninstallRegistry.Find(info.ArpReference!) is not null)
                        {
                            return new InstallOutcome.Failed("The program's uninstaller did not finish.");
                        }
                    }
                    break;
                }
            }
            var updated = _apps.Update(app.Key, a =>
            {
                a ??= app;
                a.Installed = null;
                a.ClearWarning(WarningKind.Unsigned);
                a.ClearWarning(WarningKind.NoChecksum);
                return a;
            });
            if (!updated.Favorite && !updated.IsOwnSource)
            {
                _apps.Remove(app.Key);
            }
            _history.Add(new HistoryEntry(DateTimeOffset.UtcNow, HistoryKind.Uninstalled, app.Key, app.Name, info.Version, null, null));
            return new InstallOutcome.Success(updated, false, []);
        }
        catch (Exception e) when (e is PackageException or IOException or UnauthorizedAccessException)
        {
            return new InstallOutcome.Failed(e.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Notices apps that were removed outside RepoShelf (for example in Windows Settings).</summary>
    public void RefreshInstalledState()
    {
        foreach (var app in _apps.All.Where(a => a.Installed is not null))
        {
            var info = app.Installed!;
            var present = info.Type switch
            {
                InstallType.Portable => info.MainExecutable is not null && File.Exists(Path.Combine(_portable.AppDir(app.Key), info.MainExecutable.Replace('/', '\\'))),
                InstallType.Msi => info.MsiProductCode is null || MsiPackage.InstalledVersion(info.MsiProductCode) is not null,
                InstallType.Msix => info.MsixName is null || SafeMsixVersion(info) is not null,
                _ => info.ArpReference is null || UninstallRegistry.Find(info.ArpReference) is not null,
            };
            if (!present)
            {
                _apps.Update(app.Key, a =>
                {
                    a!.Installed = null;
                    a.SetWarning(WarningKind.UninstalledOutside, WarningLevel.Info, DateTimeOffset.UtcNow);
                    return a;
                });
            }
            else if (info.Type == InstallType.Msi && info.MsiProductCode is not null && MsiPackage.InstalledVersion(info.MsiProductCode) is string v && v != info.Version)
            {
                _apps.Update(app.Key, a =>
                {
                    a!.Installed!.Version = v; // updated by the program itself
                    return a;
                });
            }
        }
    }

    private static string? SafeMsixVersion(InstalledInfo info)
    {
        try
        {
            return MsixPackage.InstalledVersion(info.MsixName!, info.MsixPublisher!);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return "?";
        }
    }

    /// <summary>Starts an installed app.</summary>
    public bool Launch(TrackedApp app)
    {
        var info = app.Installed;
        if (info is null)
        {
            return false;
        }
        string? exe = null;
        if (info.Type == InstallType.Portable && info.MainExecutable is not null)
        {
            exe = Path.Combine(_portable.AppDir(app.Key), info.MainExecutable.Replace('/', '\\'));
        }
        else if (info.ArpReference is not null && UninstallRegistry.Find(info.ArpReference) is ArpEntry entry && entry.InstallLocation is string loc)
        {
            exe = Directory.Exists(loc) ? PortablePackage.FindMainExecutable(
                Directory.GetFiles(loc, "*.exe").Select(Path.GetFileName).OfType<string>().ToList(), null, app.Name, app.Repository) is string rel
                ? Path.Combine(loc, rel) : null : null;
        }
        else if (info.Type == InstallType.Msix && info.MsixName is not null)
        {
            return LaunchMsix(info);
        }
        if (exe is null || !File.Exists(exe))
        {
            return false;
        }
        RunningApps.Launch(exe);
        return true;
    }

    private static bool LaunchMsix(InstalledInfo info)
    {
        var manager = new Windows.Management.Deployment.PackageManager();
        var package = manager.FindPackagesForUser(string.Empty, info.MsixName!, info.MsixPublisher!).FirstOrDefault();
        var entry = package?.GetAppListEntries().FirstOrDefault();
        if (entry is null)
        {
            return false;
        }
        _ = entry.LaunchAsync();
        return true;
    }

    private InstallOutcome BlockChecksum(InstallPlan plan)
    {
        RecordWarning(plan, WarningKind.ChecksumMismatch, WarningLevel.Critical, null);
        Log(plan, HistoryKind.Blocked, null, "checksum mismatch");
        return new InstallOutcome.Blocked(WarningKind.ChecksumMismatch, null);
    }

    private void RecordWarning(InstallPlan plan, WarningKind kind, WarningLevel level, string? detail)
    {
        if (plan.Existing is null)
        {
            return; // nothing installed: the message is shown on the page, nothing to remember
        }
        _apps.Update(plan.Key, a =>
        {
            a ??= plan.Existing;
            a.SetWarning(kind, level, DateTimeOffset.UtcNow, detail);
            return a;
        });
    }

    private void Log(InstallPlan plan, HistoryKind kind, string? toVersion, string? detail) =>
        _history.Add(new HistoryEntry(DateTimeOffset.UtcNow, kind, plan.Key, plan.Name, plan.Existing?.Installed?.Version, toVersion ?? plan.Release.TagName, detail));
}

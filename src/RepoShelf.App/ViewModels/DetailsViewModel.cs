// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RepoShelf.App.Localization;
using RepoShelf.Core.Apps;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.GitHub;
using RepoShelf.Core.Install;
using RepoShelf.Core.Platform;
using RepoShelf.Core.Releases;

namespace RepoShelf.App.ViewModels;

public enum PrimaryAction
{
    Loading,
    Install,
    Update,
    Open,
    Unavailable,
    Retry,
}

public sealed record InfoRow(string Label, string Value);

public sealed record WarningRow(string Text, WarningLevel Level)
{
    public bool IsCritical => Level == WarningLevel.Critical;

    public bool IsWarning => Level == WarningLevel.Warning;
}

public sealed class FileOption
{
    public FileOption(AssetCandidate candidate) => Candidate = candidate;

    public AssetCandidate Candidate { get; }

    public string Label => $"{Candidate.Asset.Name} ({Loc.Size(Candidate.Asset.Size)})";
}

/// <summary>
/// The app page: one big button on top (install, update or open), a short description under it, and everything else
/// behind "Show details".
/// </summary>
public sealed class DetailsViewModel : ObservableObject, IRefreshable
{
    private readonly MainViewModel _main;
    private readonly Services _s;
    private readonly CatalogApp? _entry;
    private TrackedApp? _tracked;
    private GitHubRepository? _repo;
    private GitHubRelease? _release;
    private AssetCandidate? _asset;
    private IReadOnlyList<GitHubRelease> _releases = [];
    private PrimaryAction _action = PrimaryAction.Loading;
    private string? _loadError;
    private bool _showDetails;
    private bool _readmeLoaded;
    private string? _readme;
    private FileOption? _selectedFile;
    private ImageSource? _icon;

    public DetailsViewModel(MainViewModel main, string key, CatalogApp? entry, TrackedApp? tracked)
    {
        _main = main;
        _s = main.Services;
        Key = key;
        _entry = entry;
        _tracked = tracked ?? _s.Apps.Get(key);
        Owner = _tracked?.Owner ?? entry!.Owner;
        Repository = _tracked?.Repository ?? entry!.Repository;
        Name = entry?.Name ?? _tracked!.Name;
        Operation = main.Operations.StateFor(key);
        Operation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OperationState.IsRunning))
            {
                Raise(nameof(IsBusy));
                Raise(nameof(PrimaryEnabled));
            }
        };
        main.Operations.Finished += OnFinished;
        PrimaryCommand = new AsyncCommand(PrimaryAsync, () => PrimaryEnabled);
        ToggleDetailsCommand = new RelayCommand(ToggleDetails);
        OpenGitHubCommand = new RelayCommand(() => RunningApps.OpenUrl(new Uri($"https://github.com/{Owner}/{Repository}")));
        OpenReleaseCommand = new RelayCommand(() => RunningApps.OpenUrl(new Uri(_release?.HtmlUrl is { Length: > 0 } u ? u : $"https://github.com/{Owner}/{Repository}/releases")));
        OpenFolderCommand = new RelayCommand(() => RunningApps.OpenFolder(_tracked?.Installed?.InstallDir ?? string.Empty), () => _tracked?.Installed?.InstallDir is not null);
        UninstallCommand = new AsyncCommand(UninstallAsync, () => _tracked?.IsInstalled == true && !IsBusy);
        FavoriteCommand = new RelayCommand(ToggleFavorite);
        MonitorCommand = new RelayCommand(ToggleMonitor, () => _tracked is not null);
        FollowCommand = new RelayCommand(Follow, () => _tracked is null);
        SkipCommand = new RelayCommand(Skip, () => _tracked?.UpdateAvailable == true);
        RemoveFromListCommand = new RelayCommand(RemoveFromList, () => _tracked is not null && !_tracked.IsInstalled);
        InstallSelectedCommand = new AsyncCommand(InstallSelectedAsync, () => _selectedFile is not null && !IsBusy);
        LoadImagesAutomatically = _s.Settings.Current.LoadReadmeImages;
        if (entry?.IconSha256 is string sha)
        {
            _ = LoadIconAsync(entry.Id, sha);
        }
        else if (_tracked?.Installed?.MainExecutable is string exe && _tracked.Installed.InstallDir is string dir)
        {
            _icon = AppTileViewModel.IconFromExe(System.IO.Path.Combine(dir, exe.Replace('/', '\\')));
        }
        _ = LoadAsync();
    }

    public string Key { get; }

    public string Name { get; }

    public string Owner { get; private set; }

    public string Repository { get; private set; }

    public string Developer => Loc.F("Details_By", Owner);

    public string Letter => Name.Length > 0 ? char.ToUpperInvariant(Name[0]).ToString() : "?";

    public ImageSource? Icon { get => _icon; private set { Set(ref _icon, value); Raise(nameof(HasIcon)); } }

    public bool HasIcon => _icon is not null;

    public OperationState Operation { get; }

    public bool IsBusy => Operation.IsRunning;

    public bool IsOwnSource => _entry is null;

    // ---- The big button ----

    public PrimaryAction Action { get => _action; private set { Set(ref _action, value); RaisePrimary(); } }

    public string PrimaryText => _action switch
    {
        PrimaryAction.Install => Loc.Get("Details_Install"),
        PrimaryAction.Update => Loc.Get("Details_Update"),
        PrimaryAction.Open => Loc.Get("Details_Open"),
        PrimaryAction.Unavailable => Loc.Get("Details_NoFile"),
        PrimaryAction.Retry => Loc.Get("Details_Retry"),
        _ => Loc.Get("Details_Loading"),
    };

    public string PrimaryGlyph => _action switch
    {
        PrimaryAction.Install => "",
        PrimaryAction.Update => "",
        PrimaryAction.Open => "",
        PrimaryAction.Retry => "",
        _ => "",
    };

    public bool PrimaryEnabled => !IsBusy && _action is PrimaryAction.Install or PrimaryAction.Update or PrimaryAction.Open or PrimaryAction.Retry
        && !(_action is PrimaryAction.Install or PrimaryAction.Update && (_tracked?.HasCriticalWarning ?? false) && BlocksInstall);

    /// <summary>"Open" next to the big "Update" button.</summary>
    public bool ShowSecondaryOpen => _action == PrimaryAction.Update && _tracked?.IsInstalled == true;

    public ICommand PrimaryCommand { get; }

    /// <summary>The line under the button: version, where to find the app, or what Windows will ask.</summary>
    public string Note
    {
        get
        {
            if (_loadError is not null)
            {
                return _loadError;
            }
            var installed = _tracked?.Installed;
            return _action switch
            {
                PrimaryAction.Install when _asset is not null => (_release is null ? string.Empty : Loc.F("Details_VersionAndSize", VersionOf(_release), Loc.Size(_asset.Asset.Size)) + " ")
                    + (_asset.MayNeedWindowsPrompt ? Loc.Get("Details_WindowsMayAsk") : Loc.Get("Details_WhereToFind")),
                PrimaryAction.Update when installed is not null && _release is not null => Loc.F("Details_UpdateNote", installed.Version, VersionOf(_release))
                    + (_asset?.MayNeedWindowsPrompt == true ? " " + Loc.Get("Details_WindowsMayAsk") : string.Empty),
                PrimaryAction.Open when installed is not null => Loc.F("Details_UpToDate", installed.Version),
                PrimaryAction.Unavailable => Loc.Get("Details_NoFileNote"),
                _ => string.Empty,
            };
        }
    }

    public string Summary => _entry?.SummaryFor(Loc.Instance.Language) ?? _repo?.Description ?? string.Empty;

    public bool HasSummary => Summary.Length > 0;

    public string NotInCatalogNote => Loc.Get("Details_NotInCatalog");

    // ---- Warnings ----

    public ObservableCollection<WarningRow> Warnings { get; } = [];

    public bool HasWarnings => Warnings.Count > 0;

    /// <summary>A critical warning that stops the button (repository replaced etc.).</summary>
    private bool BlocksInstall => _tracked?.Warnings.Any(w => w.Level == WarningLevel.Critical && w.Kind == WarningKind.RepositoryReplaced) ?? false;

    // ---- Details ----

    public bool ShowDetails { get => _showDetails; private set { Set(ref _showDetails, value); Raise(nameof(DetailsToggleText)); Raise(nameof(DetailsToggleGlyph)); } }

    public string DetailsToggleText => _showDetails ? Loc.Get("Details_ShowLess") : Loc.Get("Details_ShowMore");

    public string DetailsToggleGlyph => _showDetails ? "" : "";

    public ICommand ToggleDetailsCommand { get; }

    public ObservableCollection<InfoRow> Info { get; } = [];

    public string? ReleaseNotes => string.IsNullOrWhiteSpace(_release?.Body) ? null : _release!.Body;

    public bool HasReleaseNotes => ReleaseNotes is not null;

    public string? Readme { get => _readme; private set { Set(ref _readme, value); Raise(nameof(HasReadme)); } }

    public bool HasReadme => _readme is not null;

    public bool ReadmeMissing => _readmeLoaded && _readme is null;

    /// <summary>Base for relative links and images of the README: (owner, repository).</summary>
    public (string Owner, string Repo) ReadmeBase => (Owner, Repository);

    public bool LoadImagesAutomatically { get; }

    public ObservableCollection<FileOption> Files { get; } = [];

    public bool HasOtherFiles => Files.Count > 1;

    public FileOption? SelectedFile { get => _selectedFile; set => Set(ref _selectedFile, value); }

    public bool IsFavorite => _tracked?.Favorite ?? false;

    public bool IsMonitored => _tracked?.Monitored ?? false;

    public string FavoriteText => IsFavorite ? Loc.Get("Details_FavoriteRemove") : Loc.Get("Details_FavoriteAdd");

    public string MonitorText => IsMonitored ? Loc.Get("Details_MonitorOff") : Loc.Get("Details_MonitorOn");

    public bool IsTracked => _tracked is not null;

    public bool IsInstalled => _tracked?.IsInstalled ?? false;

    public bool CanFollow => _tracked is null;

    public ICommand OpenGitHubCommand { get; }

    public ICommand OpenReleaseCommand { get; }

    public ICommand OpenFolderCommand { get; }

    public ICommand UninstallCommand { get; }

    public ICommand FavoriteCommand { get; }

    public ICommand MonitorCommand { get; }

    public ICommand FollowCommand { get; }

    public ICommand SkipCommand { get; }

    public ICommand RemoveFromListCommand { get; }

    public ICommand InstallSelectedCommand { get; }

    public void Refresh()
    {
        _tracked = _s.Apps.Get(Key);
        UpdateAction();
        BuildInfo();
        BuildWarnings();
        RaiseAll();
    }

    private async Task LoadIconAsync(string id, string sha)
    {
        var bytes = await _s.Icons.CatalogIconAsync(id, sha, _s.Catalog.IconUrl(id), CancellationToken.None);
        if (bytes is not null)
        {
            Icon = AppTileViewModel.ImageFromBytes(bytes, 320);
        }
    }

    private async Task LoadAsync()
    {
        _loadError = null;
        Action = PrimaryAction.Loading;
        BuildWarnings();
        try
        {
            _repo = await _s.GitHub.GetRepositoryAsync(Owner, Repository, CancellationToken.None);
            var latest = await _s.LatestAsync(_repo.Owner, _repo.Name, _entry, _tracked, CancellationToken.None);
            _releases = latest?.All ?? await _s.GitHub.GetReleasesAsync(_repo.Owner, _repo.Name, 15, CancellationToken.None);
            _release = latest?.Release;
            _asset = latest?.Asset;
            Files.Clear();
            if (_release is not null)
            {
                foreach (var c in AssetSelector.Candidates(_release, null, AssetClassifier.MachineArch))
                {
                    Files.Add(new FileOption(c));
                }
                SelectedFile = Files.FirstOrDefault(f => f.Candidate.Asset.Id == _asset?.Asset.Id) ?? Files.FirstOrDefault();
            }
            if (_tracked is not null && latest is { } l)
            {
                _s.Apps.Update(Key, a =>
                {
                    a!.Latest = new LatestRelease(l.Release.Id, l.Release.TagName, ReleaseVersion.TryParse(l.Release.TagName)?.ToString(),
                        l.Release.PublishedAt, l.Asset.Asset.Name, l.Asset.Asset.Size, l.Release.Prerelease);
                    a.LastChecked = DateTimeOffset.UtcNow;
                    return a;
                });
                _tracked = _s.Apps.Get(Key);
            }
        }
        catch (GitHubRateLimitException e)
        {
            _loadError = Loc.F("Banner_RateLimit", Loc.DateTime(e.ResetAt));
        }
        catch (GitHubNotFoundException)
        {
            _loadError = Loc.Get("Warn_RepositoryMissing");
        }
        catch (Exception e) when (e is GitHubException or HttpRequestException or Core.Net.HttpFailureException or TaskCanceledException or System.IO.IOException)
        {
            _loadError = Loc.Get("Details_LoadFailed");
        }
        UpdateAction();
        BuildInfo();
        BuildWarnings();
        RaiseAll();
    }

    private void UpdateAction()
    {
        var installed = _tracked?.IsInstalled ?? false;
        if (_loadError is not null && !installed)
        {
            Action = PrimaryAction.Retry;
        }
        else if (installed && _tracked!.UpdateAvailable && _asset is not null)
        {
            Action = PrimaryAction.Update;
        }
        else if (installed)
        {
            Action = PrimaryAction.Open;
        }
        else
        {
            Action = _asset is null ? (_release is null && _loadError is null && _repo is null ? PrimaryAction.Loading : PrimaryAction.Unavailable) : PrimaryAction.Install;
        }
    }

    private async Task PrimaryAsync()
    {
        switch (_action)
        {
            case PrimaryAction.Open:
                if (_tracked is not null && !_s.Installer.Launch(_tracked))
                {
                    _main.ShowToast(Loc.Get("Details_CannotOpen"));
                }
                break;
            case PrimaryAction.Retry:
                await LoadAsync();
                break;
            case PrimaryAction.Install or PrimaryAction.Update when _release is not null && _asset is not null:
                await InstallAsync(_release, _asset);
                break;
        }
    }

    private async Task InstallSelectedAsync()
    {
        if (_release is not null && _selectedFile is not null)
        {
            await InstallAsync(_release, _selectedFile.Candidate);
        }
    }

    private async Task InstallAsync(GitHubRelease release, AssetCandidate asset)
    {
        // Own sources are added to the list before the first installation (so their warnings can be remembered).
        if (_entry is null && _tracked is null)
        {
            Follow();
        }
        var plan = _s.Plan(Key, Name, Owner, Repository, _entry, release, asset);
        var outcome = await _main.Operations.InstallAsync(plan);
        if (outcome is InstallOutcome.Success { App.Installed: not null } s && plan.Existing?.Installed is null)
        {
            _main.ShowToast(Loc.Get(s.App.Installed.Type == InstallType.Portable ? "Toast_FindInStartMenu" : "Result_Installed"));
        }
    }

    private async Task UninstallAsync()
    {
        if (_tracked?.Installed is null)
        {
            return;
        }
        var portable = _tracked.Installed.Type == InstallType.Portable;
        var (yes, removeData) = await _main.AskWithCheckAsync(Loc.F("Confirm_Uninstall_Title", Name), Loc.Get("Confirm_Uninstall_Text"),
            Loc.Get("Confirm_Uninstall_Yes"), Loc.Get("Common_Cancel"), portable ? Loc.Get("Confirm_Uninstall_Data") : null, danger: true);
        if (yes)
        {
            await _main.Operations.UninstallAsync(_tracked, removeData);
        }
    }

    /// <summary>Starts the uninstall question right away (Windows Settings → Apps → Uninstall).</summary>
    public Task StartUninstallAsync() => UninstallAsync();

    private void OnFinished(object? sender, string key)
    {
        if (key == Key)
        {
            Application.Current?.Dispatcher.BeginInvoke(Refresh);
        }
    }

    private void ToggleDetails()
    {
        ShowDetails = !ShowDetails;
        if (ShowDetails && !_readmeLoaded)
        {
            _ = LoadReadmeAsync();
        }
    }

    private async Task LoadReadmeAsync()
    {
        try
        {
            var readme = await _s.GitHub.GetReadmeAsync(Owner, Repository, CancellationToken.None);
            Readme = readme?.Markdown;
        }
        catch (Exception e) when (e is GitHubException or HttpRequestException or Core.Net.HttpFailureException or TaskCanceledException)
        {
            Readme = null;
        }
        _readmeLoaded = true;
        Raise(nameof(ReadmeMissing));
    }

    private void Follow()
    {
        _tracked = _s.Apps.Update(Key, a => a ?? new TrackedApp
        {
            Key = Key,
            CatalogId = _entry?.Id,
            Owner = Owner,
            Repository = Repository,
            RepositoryId = _repo?.Id ?? _entry?.RepositoryId,
            Name = Name,
            IsOwnSource = _entry is null,
            Monitored = true,
            AddedAt = DateTimeOffset.UtcNow,
        });
        Refresh();
    }

    private void ToggleFavorite()
    {
        if (_tracked is null)
        {
            Follow();
        }
        _tracked = _s.Apps.Update(Key, a =>
        {
            a!.Favorite = !a.Favorite;
            return a;
        });
        Raise(nameof(IsFavorite));
        Raise(nameof(FavoriteText));
    }

    private void ToggleMonitor()
    {
        _tracked = _s.Apps.Update(Key, a =>
        {
            a!.Monitored = !a.Monitored;
            return a;
        });
        Raise(nameof(IsMonitored));
        Raise(nameof(MonitorText));
    }

    private void Skip()
    {
        if (_tracked?.Latest is null)
        {
            return;
        }
        _tracked = _s.Apps.Update(Key, a =>
        {
            a!.SkippedReleaseId = a.Latest!.ReleaseId;
            return a;
        });
        Refresh();
    }

    private void RemoveFromList()
    {
        _s.Apps.Remove(Key);
        _tracked = null;
        _main.GoBack();
    }

    private void BuildInfo()
    {
        Info.Clear();
        var installed = _tracked?.Installed;
        if (installed is not null)
        {
            Info.Add(new InfoRow(Loc.Get("Info_InstalledVersion"), installed.Version));
            Info.Add(new InfoRow(Loc.Get("Info_InstalledAt"), Loc.Date(installed.InstalledAt)));
            Info.Add(new InfoRow(Loc.Get("Info_Signer"), installed.Signer.Kind == Core.Security.SignerKind.Unsigned ? Loc.Get("Info_NotSigned") : installed.Signer.Display));
            if (installed.InstallDir is not null)
            {
                Info.Add(new InfoRow(Loc.Get("Info_Folder"), installed.InstallDir));
            }
        }
        if (_release is not null)
        {
            Info.Add(new InfoRow(Loc.Get("Info_Version"), VersionOf(_release) + (_release.Prerelease ? " (" + Loc.Get("Info_Prerelease") + ")" : string.Empty)));
            Info.Add(new InfoRow(Loc.Get("Info_Released"), Loc.Date(_release.PublishedAt)));
        }
        if (_asset is not null)
        {
            Info.Add(new InfoRow(Loc.Get("Info_File"), $"{_asset.Asset.Name} ({Loc.Size(_asset.Asset.Size)})"));
            Info.Add(new InfoRow(Loc.Get("Info_Type"), Loc.Get("Type_" + _asset.Type)));
        }
        if (_repo is not null)
        {
            var license = _repo.LicenseSpdx ?? (_repo.LicenseName is null or "Other" ? null : _repo.LicenseName);
            Info.Add(new InfoRow(Loc.Get("Info_License"), license ?? Loc.Get("Info_LicenseOther")));
        }
        Info.Add(new InfoRow(Loc.Get("Info_Developer"), Owner));
        Info.Add(new InfoRow(Loc.Get("Info_Repository"), $"github.com/{Owner}/{Repository}"));
        Raise(nameof(HasOtherFiles));
    }

    private void BuildWarnings()
    {
        Warnings.Clear();
        foreach (var w in _tracked?.Warnings.OrderByDescending(w => w.Level) ?? Enumerable.Empty<AppWarning>())
        {
            Warnings.Add(new WarningRow(Loc.F("Warn_" + w.Kind, w.Detail), w.Level));
        }
        if (_repo?.Archived == true && Warnings.All(w => !w.Text.Equals(Loc.Get("Warn_RepositoryArchived"), StringComparison.Ordinal)))
        {
            Warnings.Add(new WarningRow(Loc.Get("Warn_RepositoryArchived"), WarningLevel.Info));
        }
        Raise(nameof(HasWarnings));
    }

    private static string VersionOf(GitHubRelease r) => ReleaseVersion.TryParse(r.TagName)?.ToString() ?? r.TagName;

    private void RaisePrimary()
    {
        Raise(nameof(PrimaryText));
        Raise(nameof(PrimaryGlyph));
        Raise(nameof(PrimaryEnabled));
        Raise(nameof(ShowSecondaryOpen));
        Raise(nameof(Note));
    }

    public ICommand OpenCommand => new RelayCommand(() =>
    {
        if (_tracked is not null && !_s.Installer.Launch(_tracked))
        {
            _main.ShowToast(Loc.Get("Details_CannotOpen"));
        }
    });
}

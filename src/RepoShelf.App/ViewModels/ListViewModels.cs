// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using RepoShelf.App.Localization;
using RepoShelf.Core.Apps;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.GitHub;
using RepoShelf.Core.Install;
using RepoShelf.Core.Releases;
using RepoShelf.Core.Util;

namespace RepoShelf.App.ViewModels;

/// <summary>"My apps": installed, followed, favorite and self-added apps.</summary>
public sealed class MyAppsViewModel : ObservableObject, IRefreshable
{
    private readonly MainViewModel _main;

    public MyAppsViewModel(MainViewModel main)
    {
        _main = main;
        AddRepoCommand = new RelayCommand(() => main.Open(new AddRepoViewModel(main)));
        Refresh();
    }

    public ObservableCollection<AppTileViewModel> Installed { get; } = [];

    public ObservableCollection<AppTileViewModel> Others { get; } = [];

    public bool HasInstalled => Installed.Count > 0;

    public bool HasOthers => Others.Count > 0;

    public bool IsEmpty => Installed.Count == 0 && Others.Count == 0;

    public ICommand AddRepoCommand { get; }

    public void Refresh()
    {
        _main.Services.Installer.RefreshInstalledState();
        Installed.Clear();
        Others.Clear();
        var lang = Loc.Instance.Language;
        foreach (var app in _main.Services.Apps.All)
        {
            var entry = _main.Services.CatalogEntry(app.CatalogId);
            var tile = new AppTileViewModel(_main, app.Key, app.Name, entry?.SummaryFor(lang), entry, app);
            (app.IsInstalled ? Installed : Others).Add(tile);
        }
        Raise(nameof(HasInstalled));
        Raise(nameof(HasOthers));
        Raise(nameof(IsEmpty));
    }
}

/// <summary>"Updates": one button updates everything; each app also has its own button.</summary>
public sealed class UpdatesViewModel : ObservableObject, IRefreshable
{
    private readonly MainViewModel _main;
    private bool _checking;
    private string _status = string.Empty;

    public UpdatesViewModel(MainViewModel main)
    {
        _main = main;
        CheckCommand = new AsyncCommand(CheckAsync, () => !_checking);
        UpdateAllCommand = new AsyncCommand(UpdateAllAsync, () => !_checking && Items.Count > 0);
        UpdateOneCommand = new AsyncCommand(p => UpdateOneAsync((AppTileViewModel)p!));
        Refresh();
        var last = main.Services.Apps.All.Where(a => a.LastChecked is not null).Select(a => a.LastChecked).DefaultIfEmpty().Max();
        if (last is null || DateTimeOffset.UtcNow - last > TimeSpan.FromHours(1))
        {
            CheckCommand.Execute(null);
        }
    }

    public ObservableCollection<AppTileViewModel> Items { get; } = [];

    public bool IsChecking { get => _checking; private set { Set(ref _checking, value); Raise(nameof(IsEmpty)); } }

    public bool IsEmpty => Items.Count == 0 && !_checking;

    public string Status { get => _status; private set => Set(ref _status, value); }

    public ICommand CheckCommand { get; }

    public ICommand UpdateAllCommand { get; }

    public ICommand UpdateOneCommand { get; }

    public OperationState StateOf(string key) => _main.Operations.StateFor(key);

    public void Refresh()
    {
        Items.Clear();
        var lang = Loc.Instance.Language;
        foreach (var app in _main.Services.Apps.All.Where(a => a.UpdateAvailable && a.Monitored))
        {
            var entry = _main.Services.CatalogEntry(app.CatalogId);
            Items.Add(new AppTileViewModel(_main, app.Key, app.Name, entry?.SummaryFor(lang), entry, app) { Operation = _main.Operations.StateFor(app.Key) });
        }
        var last = _main.Services.Apps.All.Where(a => a.LastChecked is not null).Select(a => a.LastChecked).DefaultIfEmpty().Max();
        if (!_checking)
        {
            Status = Items.Count > 0 ? Loc.F("Updates_Found", Items.Count) : Loc.Get("Updates_None");
            if (last is not null)
            {
                Status += " " + Loc.F("Updates_LastCheck", Loc.DateTime(last));
            }
        }
        Raise(nameof(IsEmpty));
        _main.RefreshCounts();
    }

    private async Task CheckAsync()
    {
        IsChecking = true;
        Status = Loc.F("Updates_Checking", 0, "…");
        try
        {
            var progress = new Progress<(int Done, int Total)>(p => Status = Loc.F("Updates_Checking", p.Done, p.Total));
            var summary = await Task.Run(() => _main.Services.Checker.CheckAllAsync(progress, CancellationToken.None));
            IsChecking = false;
            Refresh();
            if (summary.StoppedByRateLimit)
            {
                Status = Loc.F("Updates_RateLimited", Loc.DateTime(summary.RateLimitReset));
            }
        }
        finally
        {
            IsChecking = false;
        }
    }

    private async Task UpdateAllAsync()
    {
        foreach (var item in Items.ToList())
        {
            await UpdateOneAsync(item);
        }
        Refresh();
    }

    private async Task UpdateOneAsync(AppTileViewModel tile)
    {
        var s = _main.Services;
        var app = s.Apps.Get(tile.Key);
        if (app is null || _main.Operations.IsBusy(app.Key))
        {
            return;
        }
        var entry = s.CatalogEntry(app.CatalogId);
        var state = _main.Operations.StateFor(app.Key);
        try
        {
            var latest = await s.LatestAsync(app.Owner, app.Repository, entry, app, CancellationToken.None);
            if (latest is null)
            {
                state.Result = Loc.Get("Details_NoFile");
                return;
            }
            await _main.Operations.InstallAsync(s.Plan(app.Key, app.Name, app.Owner, app.Repository, entry, latest.Value.Release, latest.Value.Asset));
        }
        catch (Exception e) when (e is GitHubException or HttpRequestException or Core.Net.HttpFailureException or TaskCanceledException)
        {
            state.Result = e is GitHubRateLimitException ? Loc.Get("Result_RateLimit") : Loc.Get("Details_LoadFailed");
            state.ResultIsError = true;
        }
        Refresh();
    }
}

public sealed class HistoryRow
{
    public HistoryRow(HistoryEntry e)
    {
        Entry = e;
        When = Loc.DateTime(e.At);
        What = Loc.Get("HistoryKind_" + e.Kind);
        App = e.AppName ?? "RepoShelf";
        Versions = (e.FromVersion, e.ToVersion) switch
        {
            (string a, string b) => $"{a} → {b}",
            (null, string b) => b,
            (string a, null) => a,
            _ => string.Empty,
        };
        IsProblem = e.Kind is HistoryKind.Failed or HistoryKind.Blocked or HistoryKind.Warning;
    }

    public HistoryEntry Entry { get; }

    public string When { get; }

    public string What { get; }

    public string App { get; }

    public string Versions { get; }

    public string? Detail => Entry.Detail;

    public bool IsProblem { get; }
}

public sealed class HistoryViewModel : ObservableObject, IRefreshable
{
    private readonly MainViewModel _main;
    private string _query = string.Empty;

    public HistoryViewModel(MainViewModel main)
    {
        _main = main;
        ClearCommand = new AsyncCommand(async () =>
        {
            if (await main.AskAsync(Loc.Get("History_Clear"), Loc.Get("History_ClearText"), Loc.Get("History_Clear"), Loc.Get("Common_Cancel"), danger: true))
            {
                main.Services.History.Clear();
                Refresh();
            }
        });
        Refresh();
    }

    public ObservableCollection<HistoryRow> Rows { get; } = [];

    public bool IsEmpty => Rows.Count == 0;

    public string Query
    {
        get => _query;
        set
        {
            if (Set(ref _query, value))
            {
                Refresh();
            }
        }
    }

    public ICommand ClearCommand { get; }

    public void Refresh()
    {
        Rows.Clear();
        var words = TextSafety.FoldForSearch(_query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var e in _main.Services.History.All.Take(1000))
        {
            var row = new HistoryRow(e);
            var hay = TextSafety.FoldForSearch($"{row.App} {row.What} {row.Versions} {row.Detail}");
            if (words.All(w => hay.Contains(w, StringComparison.Ordinal)))
            {
                Rows.Add(row);
            }
        }
        Raise(nameof(IsEmpty));
    }
}

/// <summary>Adding a public GitHub repository by address or owner/name, with a step-by-step check.</summary>
public sealed class AddRepoViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string _input = string.Empty;
    private string? _message;
    private bool _messageIsError;
    private bool _checking;
    private (string Owner, string Repo, GitHubRepository Info)? _found;

    public AddRepoViewModel(MainViewModel main)
    {
        _main = main;
        CheckCommand = new AsyncCommand(CheckAsync, () => !_checking && _input.Trim().Length > 2);
        OpenCommand = new RelayCommand(OpenFound, () => _found is not null);
    }

    public string Input { get => _input; set { if (Set(ref _input, value)) { Found = null; Message = null; } } }

    public string? Message { get => _message; private set { Set(ref _message, value); Raise(nameof(HasMessage)); } }

    public bool HasMessage => _message is not null;

    public bool MessageIsError { get => _messageIsError; private set => Set(ref _messageIsError, value); }

    public bool IsChecking { get => _checking; private set => Set(ref _checking, value); }

    public bool HasFound => _found is not null;

    public string FoundTitle => _found is { } f ? Loc.F("AddRepo_Found", f.Info.FullName) : string.Empty;

    public string FoundDescription => _found?.Info.Description ?? string.Empty;

    private (string Owner, string Repo, GitHubRepository Info)? Found { get => _found; set { _found = value; Raise(nameof(HasFound)); Raise(nameof(FoundTitle)); Raise(nameof(FoundDescription)); } }

    public ICommand CheckCommand { get; }

    public ICommand OpenCommand { get; }

    /// <summary>Reads "owner/name", "github.com/owner/name" or a full https address (also with /releases etc.).</summary>
    public static (string? Owner, string? Repo) ParseInput(string input)
    {
        var s = input.Trim().TrimEnd('/');
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            s = s[..^4];
        }
        foreach (var prefix in new[] { "https://github.com/", "http://github.com/", "https://www.github.com/", "github.com/", "www.github.com/" })
        {
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                s = s[prefix.Length..];
                var parts = s.Split('/');
                s = parts.Length >= 2 ? parts[0] + "/" + parts[1] : s;
                break;
            }
        }
        return Core.Catalog.CatalogParser.SplitRepository(s);
    }

    private async Task CheckAsync()
    {
        var (owner, repo) = ParseInput(_input);
        Found = null;
        if (owner is null || repo is null)
        {
            Show(Loc.Get("AddRepo_Invalid"), true);
            return;
        }
        IsChecking = true;
        Show(Loc.Get("AddRepo_Checking"), false);
        try
        {
            var s = _main.Services;
            var info = await s.GitHub.GetRepositoryAsync(owner, repo, CancellationToken.None);
            var entry = s.Catalog.Current?.Apps.FirstOrDefault(a => (a.RepositoryId is long id && id == info.Id)
                || string.Equals(a.RepositoryPath, info.FullName, StringComparison.OrdinalIgnoreCase));
            if (entry is not null)
            {
                Show(Loc.Get("AddRepo_AlreadyInCatalog"), false);
                _main.OpenCatalogApp(entry);
                return;
            }
            var releases = await s.GitHub.GetReleasesAsync(info.Owner, info.Name, 15, CancellationToken.None);
            Found = (info.Owner, info.Name, info);
            if (releases.Count == 0)
            {
                Show(Loc.Get("AddRepo_NoReleases"), true);
            }
            else if (ReleasePicker.Latest(releases, null, true, TimeSpan.Zero, DateTimeOffset.UtcNow, AssetClassifier.MachineArch) is null)
            {
                Show(Loc.Get("AddRepo_NoWindows"), true);
            }
            else
            {
                Show(Loc.Get("AddRepo_Warning"), false);
            }
        }
        catch (GitHubNotFoundException)
        {
            Show(Loc.Get("AddRepo_NotFound"), true);
        }
        catch (GitHubRateLimitException e)
        {
            Show(Loc.F("Banner_RateLimit", Loc.DateTime(e.ResetAt)), true);
        }
        catch (Exception e) when (e is GitHubException or HttpRequestException or Core.Net.HttpFailureException or TaskCanceledException)
        {
            Show(Loc.Get("Details_LoadFailed"), true);
        }
        finally
        {
            IsChecking = false;
        }
    }

    private void OpenFound()
    {
        if (_found is not { } f)
        {
            return;
        }
        var key = InstallCoordinator.OwnSourceKey(f.Owner, f.Repo);
        var existing = _main.Services.Apps.FindByRepository(f.Owner, f.Repo, f.Info.Id);
        if (existing is null)
        {
            _main.Services.Apps.Update(key, _ => new TrackedApp
            {
                Key = key,
                Owner = f.Owner,
                Repository = f.Repo,
                RepositoryId = f.Info.Id,
                Name = TextSafety.IsDisplaySafe(f.Info.Name) ? f.Info.Name : f.Repo,
                IsOwnSource = true,
                Monitored = true,
                AddedAt = DateTimeOffset.UtcNow,
            });
        }
        _main.OpenApp(existing?.Key ?? key);
    }

    private void Show(string text, bool error)
    {
        Message = text;
        MessageIsError = error;
    }
}

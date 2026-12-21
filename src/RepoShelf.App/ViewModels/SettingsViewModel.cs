// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using RepoShelf.App.Localization;
using RepoShelf.Core;
using RepoShelf.Core.Apps;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.Platform;
using RepoShelf.Core.SelfUpdate;
using RepoShelf.Core.Settings;

namespace RepoShelf.App.ViewModels;

public sealed record Choice<T>(T Value, string Label);

public sealed class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly SettingsStore _store;
    private string? _selfUpdateStatus;
    private SelfUpdateOffer? _offer;
    private string? _catalogStatus;

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        _store = main.Services.Settings;
        IconSizes = [new(Core.Settings.IconSize.Small, Loc.Get("IconSize_Small")), new(Core.Settings.IconSize.Medium, Loc.Get("IconSize_Medium")),
            new(Core.Settings.IconSize.Large, Loc.Get("IconSize_Large")), new(Core.Settings.IconSize.ExtraLarge, Loc.Get("IconSize_ExtraLarge"))];
        Weights = [new(TextWeight.Normal, Loc.Get("Weight_Normal")), new(TextWeight.SemiBold, Loc.Get("Weight_SemiBold")), new(TextWeight.Bold, Loc.Get("Weight_Bold"))];
        Themes = [new(ThemeChoice.System, Loc.Get("Theme_System")), new(ThemeChoice.Light, Loc.Get("Theme_Light")), new(ThemeChoice.Dark, Loc.Get("Theme_Dark"))];
        LanguagesList = [new("system", Loc.Get("Lang_System")), new("hu", "Magyar"), new("en", "English")];
        Intervals =
        [
            new(CheckInterval.Manual, Loc.Get("Interval_Manual")), new(CheckInterval.Hours6, Loc.Get("Interval_Hours6")),
            new(CheckInterval.Hours12, Loc.Get("Interval_Hours12")), new(CheckInterval.Daily, Loc.Get("Interval_Daily")),
            new(CheckInterval.Weekly, Loc.Get("Interval_Weekly")),
        ];
        ExportCommand = new RelayCommand(Export);
        ImportCommand = new RelayCommand(Import);
        HistoryCommand = new RelayCommand(() => main.Open(new HistoryViewModel(main)));
        CheckSelfUpdateCommand = new AsyncCommand(CheckSelfUpdateAsync);
        ApplySelfUpdateCommand = new AsyncCommand(ApplySelfUpdateAsync, () => _offer is not null);
        RefreshCatalogCommand = new AsyncCommand(RefreshCatalogAsync);
        OpenDataFolderCommand = new RelayCommand(() => RunningApps.OpenFolder(main.Services.Paths.DataDir));
        InstallSelfCommand = new RelayCommand(InstallSelf, () => !SelfInstall.IsRunningInstalled);
        SmallerCommand = new RelayCommand(() => TextScale = Math.Round(TextScale - AppSettings.TextScaleStep, 2), () => TextScale > AppSettings.MinTextScale + 0.001);
        LargerCommand = new RelayCommand(() => TextScale = Math.Round(TextScale + AppSettings.TextScaleStep, 2), () => TextScale < AppSettings.MaxTextScale - 0.001);
    }

    private AppSettings S => _store.Current;

    public IReadOnlyList<Choice<TextWeight>> Weights { get; }

    public IReadOnlyList<Choice<Core.Settings.IconSize>> IconSizes { get; }

    public Choice<Core.Settings.IconSize> IconSize
    {
        get => IconSizes.First(i => i.Value == S.IconSize);
        set { _store.Update(s => s.IconSize = value.Value); Raise(); }
    }

    public IReadOnlyList<Choice<ThemeChoice>> Themes { get; }

    public IReadOnlyList<Choice<string>> LanguagesList { get; }

    public IReadOnlyList<Choice<CheckInterval>> Intervals { get; }

    public double TextScale
    {
        get => S.ClampedTextScale;
        set
        {
            var v = Math.Clamp(value, AppSettings.MinTextScale, AppSettings.MaxTextScale);
            _store.Update(s => s.TextScale = v);
            Raise();
            Raise(nameof(TextScalePercent));
        }
    }

    public string TextScalePercent => TextScale.ToString("P0", Loc.Instance.Culture);

    public Choice<TextWeight> Weight
    {
        get => Weights.First(w => w.Value == S.TextWeight);
        set { _store.Update(s => s.TextWeight = value.Value); Raise(); }
    }

    public Choice<ThemeChoice> Theme
    {
        get => Themes.First(t => t.Value == S.Theme);
        set { _store.Update(s => s.Theme = value.Value); Raise(); }
    }

    public Choice<string> Language
    {
        get => LanguagesList.FirstOrDefault(l => l.Value == S.Language) ?? LanguagesList[0];
        set
        {
            _store.Update(s => s.Language = value.Value);
            Loc.Instance.SetLanguage(value.Value);
            _main.Navigate(Page.Settings); // rebuild the lists in the new language
        }
    }

    public Choice<CheckInterval> Interval
    {
        get => Intervals.First(i => i.Value == S.CheckInterval);
        set
        {
            _store.Update(s => s.CheckInterval = value.Value);
            if (SelfInstall.IsRunningInstalled)
            {
                SelfInstall.Schedule(value.Value);
            }
            Raise();
        }
    }

    public bool Notifications { get => S.Notifications; set { _store.Update(s => s.Notifications = value); Raise(); } }

    public bool AutoInstall { get => S.AutoInstall; set { _store.Update(s => s.AutoInstall = value); Raise(); } }

    public bool Prereleases { get => S.IncludePrereleases; set { _store.Update(s => s.IncludePrereleases = value); Raise(); } }

    public bool DesktopShortcuts { get => S.DesktopShortcuts; set { _store.Update(s => s.DesktopShortcuts = value); Raise(); } }

    public bool ReadmeImages { get => S.LoadReadmeImages; set { _store.Update(s => s.LoadReadmeImages = value); Raise(); } }

    public bool SelfUpdate { get => S.SelfUpdate == true; set { _store.Update(s => s.SelfUpdate = value); Raise(); } }

    public bool IsInstalledCopy => SelfInstall.IsRunningInstalled;

    public bool IsNotInstalledCopy => !SelfInstall.IsRunningInstalled;

    public string? SelfUpdateStatus { get => _selfUpdateStatus; private set { Set(ref _selfUpdateStatus, value); Raise(nameof(HasOffer)); } }

    public bool HasOffer => _offer is not null;

    public string Version => Loc.F("Settings_Version", SelfUpdater.CurrentVersion);

    public string CatalogInfo => _main.Services.Catalog.Current is AppCatalog c
        ? Loc.F("Settings_CatalogInfo", c.Serial, Loc.Date(c.ExpiresAt))
        : Loc.Get("Settings_NoCatalog");

    public string? CatalogStatus { get => _catalogStatus; private set => Set(ref _catalogStatus, value); }

    public ICommand ExportCommand { get; }

    public ICommand ImportCommand { get; }

    public ICommand HistoryCommand { get; }

    public ICommand CheckSelfUpdateCommand { get; }

    public ICommand ApplySelfUpdateCommand { get; }

    public ICommand RefreshCatalogCommand { get; }

    public ICommand OpenDataFolderCommand { get; }

    public ICommand InstallSelfCommand { get; }

    public ICommand SmallerCommand { get; }

    public ICommand LargerCommand { get; }

    private void Export()
    {
        var dialog = new SaveFileDialog { FileName = "reposhelf-windows-apps.json", Filter = "JSON (*.json)|*.json", DefaultExt = ".json" };
        if (dialog.ShowDialog() == true)
        {
            File.WriteAllBytes(dialog.FileName, ImportExport.Export(_main.Services.Apps.All));
            _main.ShowToast(Loc.Get("Settings_Exported"));
        }
    }

    private void Import()
    {
        var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        try
        {
            var info = new FileInfo(dialog.FileName);
            if (info.Length > ImportExport.MaxBytes)
            {
                throw new InvalidDataException();
            }
            var result = ImportExport.Import(File.ReadAllBytes(dialog.FileName), _main.Services.Apps, _main.Services.Catalog.Current);
            _main.ShowToast(Loc.F("Settings_ImportResult", result.Added, result.AlreadyPresent, result.Invalid));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _main.ShowToast(Loc.Get("Settings_ImportFailed"));
        }
    }

    private async Task CheckSelfUpdateAsync()
    {
        SelfUpdateStatus = Loc.Get("Settings_Checking");
        try
        {
            _offer = await _main.Services.SelfUpdater.CheckAsync(CancellationToken.None);
            SelfUpdateStatus = _offer is null ? Loc.Get("Settings_SelfUpToDate") : Loc.F("Settings_SelfUpdateAvailable", _offer.Manifest.Version);
        }
        catch (Exception e) when (e is Core.GitHub.GitHubException or HttpRequestException or Core.Net.HttpFailureException or TaskCanceledException)
        {
            _offer = null;
            SelfUpdateStatus = e is Core.GitHub.GitHubNotFoundException ? Loc.Get("Settings_SelfUpToDate") : Loc.Get("Details_LoadFailed");
        }
        Raise(nameof(HasOffer));
    }

    private async Task ApplySelfUpdateAsync()
    {
        if (_offer is null)
        {
            return;
        }
        if (!SelfInstall.IsRunningInstalled)
        {
            SelfUpdateStatus = Loc.Get("Settings_SelfUpdateNeedsInstall");
            return;
        }
        SelfUpdateStatus = Loc.Get("Phase_Downloading").Replace("{0}", string.Empty, StringComparison.Ordinal);
        if (await _main.Services.SelfUpdater.ApplyAsync(_offer, _main.Services.Paths.DownloadsDir, null, true, CancellationToken.None))
        {
            _main.Services.History.Add(new HistoryEntry(DateTimeOffset.UtcNow, HistoryKind.SelfUpdated, null, "RepoShelf Windows",
                SelfUpdater.CurrentVersion.ToString(), _offer.Manifest.Version, null));
            System.Windows.Application.Current.Shutdown();
        }
        else
        {
            SelfUpdateStatus = Loc.Get("Settings_SelfUpdateFailed");
        }
    }

    private async Task RefreshCatalogAsync()
    {
        CatalogStatus = Loc.Get("Settings_Checking");
        var result = await _main.Services.Catalog.RefreshAsync(_main.Services.Http, CancellationToken.None);
        CatalogStatus = Loc.Get("CatalogRefresh_" + result.Outcome);
        Raise(nameof(CatalogInfo));
    }

    private void InstallSelf()
    {
        SelfInstall.Install(desktopShortcut: true, SelfUpdater.CurrentVersion.ToString());
        SelfInstall.Schedule(S.CheckInterval);
        _main.ShowToast(Loc.Get("Welcome_Installed"));
        RunningApps.Launch(AppPaths.SelfInstallExe, "--after-install");
        System.Windows.Application.Current.Shutdown();
    }
}

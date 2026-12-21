// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Input;
using RepoShelf.App.Localization;
using RepoShelf.Core;
using RepoShelf.Core.Platform;
using RepoShelf.Core.SelfUpdate;
using RepoShelf.Core.Settings;

namespace RepoShelf.App.ViewModels;

/// <summary>First start of a downloaded copy: install RepoShelf for this user with one button (or just use it).</summary>
public sealed class WelcomeViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string? _error;

    public WelcomeViewModel(MainViewModel main)
    {
        _main = main;
        InstallCommand = new RelayCommand(Install);
        SkipCommand = new RelayCommand(() =>
        {
            main.Services.Settings.Update(s => s.SelfUpdate ??= false);
            main.Navigate(Page.Discover);
        });
        SmallerCommand = new RelayCommand(() => Scale(-AppSettings.TextScaleStep), () => main.Services.Settings.Current.TextScale > AppSettings.MinTextScale + 0.001);
        LargerCommand = new RelayCommand(() => Scale(AppSettings.TextScaleStep), () => main.Services.Settings.Current.TextScale < AppSettings.MaxTextScale - 0.001);
    }

    public string? Error { get => _error; private set { Set(ref _error, value); Raise(nameof(HasError)); } }

    public bool HasError => _error is not null;

    public bool SelfUpdate { get; set; } = true;

    public ICommand InstallCommand { get; }

    public ICommand SkipCommand { get; }

    public ICommand SmallerCommand { get; }

    public ICommand LargerCommand { get; }

    private void Scale(double delta) =>
        _main.Services.Settings.Update(s => s.TextScale = Math.Clamp(Math.Round(s.TextScale + delta, 2), AppSettings.MinTextScale, AppSettings.MaxTextScale));

    private void Install()
    {
        try
        {
            _main.Services.Settings.Update(s => s.SelfUpdate = SelfUpdate);
            SelfInstall.Install(desktopShortcut: true, SelfUpdater.CurrentVersion.ToString());
            SelfInstall.Schedule(_main.Services.Settings.Current.CheckInterval);
            RunningApps.Launch(AppPaths.SelfInstallExe, "--after-install");
            Application.Current.Shutdown();
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Error = Loc.F("Welcome_InstallFailed", e.Message);
        }
    }
}

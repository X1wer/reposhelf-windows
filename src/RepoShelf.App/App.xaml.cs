// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Windows;
using RepoShelf.App.Localization;
using RepoShelf.App.ViewModels;
using RepoShelf.App.Views;
using RepoShelf.Core;
using RepoShelf.Core.Platform;
using RepoShelf.Core.SelfUpdate;

namespace RepoShelf.App;

/// <summary>
/// Start-up. Command line (used by Windows, never needed by the user):
/// <c>--background-check</c> (scheduled task), <c>--uninstall &lt;key&gt;</c> (Settings → Apps),
/// <c>--uninstall-self</c>, <c>--open &lt;reposhelf-windows: link&gt;</c> (notifications),
/// <c>--after-self-update</c>, <c>--after-install</c>, and <c>--data-dir</c> / <c>--apps-dir</c> for tests.
/// Only one window runs at a time: a second start hands its request to the first one.
/// </summary>
public partial class App : Application
{
    private Mutex? _instance;
    private Services? _services;
    private MainViewModel? _main;
    private CancellationTokenSource? _pipeCts;

    private static string InstanceName => "RepoShelfWindows-" + (WindowsIdentity.GetCurrent().User?.Value ?? "user");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            ReportUnexpected(ex.Exception);
            ex.Handled = true;
        };
        var args = e.Args;
        string? Arg(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        var paths = AppPaths.Default(Arg("--data-dir"), Arg("--apps-dir"));

        if (args.Contains("--background-check"))
        {
            using var bg = new Mutex(false, InstanceName + "-bg", out var firstBg);
            if (firstBg)
            {
                try
                {
                    using var services = new Services(paths);
                    Loc.Instance.SetLanguage(services.Settings.Current.Language);
                    await BackgroundCheck.RunAsync(services);
                }
                catch (Exception ex)
                {
                    Log(paths, ex);
                }
            }
            Shutdown();
            return;
        }

        _instance = new Mutex(true, InstanceName, out var first);
        if (!first && (args.Contains("--after-self-update") || args.Contains("--after-install")))
        {
            // The previous copy is just closing: wait for it instead of handing over.
            try
            {
                first = _instance.WaitOne(TimeSpan.FromSeconds(20));
            }
            catch (AbandonedMutexException)
            {
                first = true;
            }
        }
        if (!first)
        {
            SendToRunningInstance(string.Join('\n', args));
            Shutdown();
            return;
        }

        SelfUpdater.CleanUpOldVersion();
        _services = new Services(paths);
        var settings = _services.Settings.Current;
        Loc.Instance.SetLanguage(settings.Language);
        Appearance.ApplyTheme(settings.Theme);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(() => Appearance.ApplyTheme(_services.Settings.Current.Theme));
        _services.Settings.Changed += (_, _) => Appearance.ApplyTheme(_services.Settings.Current.Theme);

        if (args.Contains("--after-self-update") && SelfInstall.IsRunningInstalled)
        {
            SelfInstall.Register(desktopShortcut: false, SelfUpdater.CurrentVersion.ToString());
        }

        _main = new MainViewModel(_services);
        var window = new MainWindow(_main);
        MainWindow = window;
        window.Closed += (_, _) => Shutdown();
        // Automated UI tests start the window behind all others, so it neither takes the keyboard from the user nor
        // covers what they are working on.
        var background = Environment.GetEnvironmentVariable("REPOSHELF_WINDOWS_NO_ACTIVATE") == "1";
        window.ShowActivated = !background;
        if (background)
        {
            window.SourceInitialized += (_, _) => Views.MainWindow.SendToBottom(window);
        }
        window.Show();
        StartPipeServer();

        if (args.Contains("--uninstall-self"))
        {
            await UninstallSelfAsync();
        }
        else if (Arg("--uninstall") is string key)
        {
            await UninstallFromSettingsAsync(key);
        }
        else if (Arg("--open") is string link)
        {
            _main.HandleLink(link);
        }
        else if (!SelfInstall.IsRunningInstalled && !SelfInstall.IsInstalled && Arg("--data-dir") is null)
        {
            _main.Open(new WelcomeViewModel(_main));
        }
        _ = StartupChecksAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pipeCts?.Cancel();
        _services?.Dispose();
        try
        {
            _instance?.ReleaseMutex();
        }
        catch (ApplicationException)
        {
        }
        base.OnExit(e);
    }

    /// <summary>Catalog refresh and update check after start (quietly; the pages show the results).</summary>
    private async Task StartupChecksAsync()
    {
        if (_services is null || _main is null)
        {
            return;
        }
        try
        {
            if (_services.Catalog.LastRefreshAttempt is not DateTimeOffset last || DateTimeOffset.UtcNow - last > TimeSpan.FromHours(6))
            {
                await _services.Catalog.RefreshAsync(_services.Http, CancellationToken.None);
            }
            var lastCheck = _services.Apps.All.Where(a => a.LastChecked is not null).Select(a => a.LastChecked).DefaultIfEmpty().Max();
            if (lastCheck is null || DateTimeOffset.UtcNow - lastCheck > TimeSpan.FromHours(3))
            {
                await Task.Run(() => _services.Checker.CheckAllAsync(null, CancellationToken.None));
            }
            _main.RefreshCounts();
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or Core.GitHub.GitHubException)
        {
        }
    }

    private async Task UninstallFromSettingsAsync(string key)
    {
        _main!.Navigate(Page.MyApps);
        var app = _services!.Apps.Get(key);
        if (app?.Installed is null)
        {
            _main.ShowToast(Loc.Get("Uninstall_NotFound"));
            return;
        }
        var details = new DetailsViewModel(_main, key, _services.CatalogEntry(app.CatalogId), app);
        _main.Open(details);
        await details.StartUninstallAsync();
    }

    private async Task UninstallSelfAsync()
    {
        var (yes, removeData) = await _main!.AskWithCheckAsync(Loc.Get("Self_Uninstall_Title"), Loc.Get("Self_Uninstall_Text"),
            Loc.Get("Self_Uninstall_Yes"), Loc.Get("Common_Cancel"), Loc.Get("Self_Uninstall_Data"), danger: true);
        if (!yes)
        {
            Shutdown();
            return;
        }
        // The apps stay installed: their entries in Settings → Apps keep working without RepoShelf.
        foreach (var app in _services!.Apps.All.Where(a => a.Installed?.Type == Core.Catalog.InstallType.Portable))
        {
            UninstallRegistry.MakeStandalone(app.Key, app.Installed!.InstallDir!, [app.Installed.StartMenuShortcut, app.Installed.DesktopShortcut], _services.Paths.UninstallRegistryPath);
        }
        SelfInstall.Uninstall();
        if (removeData)
        {
            var data = _services.Paths.DataDir;
            _services.Dispose();
            try
            {
                Shell.SendToRecycleBin(data);
            }
            catch (IOException)
            {
            }
        }
        Shutdown();
    }

    private static void SendToRunningInstance(string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", InstanceName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            var bytes = Encoding.UTF8.GetBytes(message);
            client.Write(bytes, 0, Math.Min(bytes.Length, 4096));
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
        }
    }

    private void StartPipeServer()
    {
        _pipeCts = new CancellationTokenSource();
        var ct = _pipeCts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(InstanceName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(ct);
                    var buffer = new byte[4096];
                    var read = await server.ReadAsync(buffer, ct);
                    var args = Encoding.UTF8.GetString(buffer, 0, read).Split('\n');
                    await Dispatcher.InvokeAsync(async () =>
                    {
                        MainWindow?.Activate();
                        if (MainWindow?.WindowState == WindowState.Minimized)
                        {
                            MainWindow.WindowState = WindowState.Normal;
                        }
                        var i = Array.IndexOf(args, "--open");
                        if (i >= 0 && i + 1 < args.Length)
                        {
                            _main?.HandleLink(args[i + 1]);
                        }
                        var u = Array.IndexOf(args, "--uninstall");
                        if (u >= 0 && u + 1 < args.Length)
                        {
                            await UninstallFromSettingsAsync(args[u + 1]);
                        }
                    });
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException)
                {
                    await Task.Delay(500, CancellationToken.None);
                }
            }
        }, ct);
    }

    /// <summary>Unexpected errors are written to the log and shown briefly; the app keeps running.</summary>
    public static void ReportUnexpected(Exception e)
    {
        if (Current is App app && app._services is not null)
        {
            Log(app._services.Paths, e);
            app._main?.ShowToast(Loc.Get("Error_Unexpected"));
        }
    }

    private static void Log(AppPaths paths, Exception e)
    {
        try
        {
            Directory.CreateDirectory(paths.LogsDir);
            File.AppendAllText(Path.Combine(paths.LogsDir, "errors.log"), $"{DateTimeOffset.Now:O} {e}\n\n");
        }
        catch (IOException)
        {
        }
    }
}

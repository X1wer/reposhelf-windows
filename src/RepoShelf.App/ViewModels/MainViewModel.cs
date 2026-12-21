// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Input;
using RepoShelf.App.Localization;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.Platform;

namespace RepoShelf.App.ViewModels;

public enum Page
{
    Discover,
    MyApps,
    Updates,
    Settings,
}

/// <summary>An in-app question (never a Windows message box): title, text, two big buttons, optional tick box.</summary>
public sealed class DialogViewModel : ObservableObject
{
    private readonly TaskCompletionSource<bool> _done = new();
    private bool _checked;

    public DialogViewModel(string title, string text, string yes, string no, string? checkBox, bool danger)
    {
        Title = title;
        Text = text;
        YesText = yes;
        NoText = no;
        CheckBoxText = checkBox;
        IsDanger = danger;
        YesCommand = new RelayCommand(() => _done.TrySetResult(true));
        NoCommand = new RelayCommand(() => _done.TrySetResult(false));
    }

    public string Title { get; }

    public string Text { get; }

    public string YesText { get; }

    public string NoText { get; }

    public string? CheckBoxText { get; }

    public bool HasCheckBox => CheckBoxText is not null;

    public bool IsDanger { get; }

    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }

    public ICommand YesCommand { get; }

    public ICommand NoCommand { get; }

    public Task<bool> Result => _done.Task;
}

public sealed class MainViewModel : ObservableObject
{
    private readonly Stack<object> _back = new();
    private object _content;
    private Page _page;
    private Page? _rootPage = Page.Discover;
    private DialogViewModel? _dialog;
    private int _updateCount;
    private bool _offline;
    private string? _toast;
    private CancellationTokenSource? _toastCts;

    public MainViewModel(Services services)
    {
        Services = services;
        Operations = new Operations(services, () => new DialogInstallUi(this));
        Discover = new DiscoverViewModel(this);
        _content = Discover;
        NavigateCommand = new RelayCommand(p => Navigate(p is Page page ? page : Enum.Parse<Page>((string)p!)));
        BackCommand = new RelayCommand(GoBack, () => _back.Count > 0);
        services.Apps.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(RefreshCounts);
        services.Catalog.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => Raise(nameof(CatalogExpired)));
        NetworkChange.NetworkAvailabilityChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(UpdateOffline);
        UpdateOffline();
        RefreshCounts();
    }

    public Services Services { get; }

    public Operations Operations { get; }

    public DiscoverViewModel Discover { get; }

    /// <summary>Brings the window to the front (set by the window).</summary>
    public Action? Activate { get; set; }

    public object Content { get => _content; private set { Set(ref _content, value); Raise(nameof(CanGoBack)); } }

    /// <summary>The selected main page; setting it (click, arrow keys, screen reader) navigates there.</summary>
    public Page Page
    {
        get => _page;
        set
        {
            if (value != _page || _back.Count > 0)
            {
                Navigate(value);
            }
        }
    }

    public DialogViewModel? Dialog { get => _dialog; private set { Set(ref _dialog, value); Raise(nameof(HasDialog)); } }

    public bool HasDialog => _dialog is not null;

    public int UpdateCount { get => _updateCount; private set { Set(ref _updateCount, value); Raise(nameof(HasUpdates)); } }

    public bool HasUpdates => _updateCount > 0;

    public bool IsOffline { get => _offline; private set => Set(ref _offline, value); }

    public bool CatalogExpired => Services.Catalog.Current?.IsExpired(DateTimeOffset.UtcNow) ?? false;

    public bool CanGoBack => _back.Count > 0;

    /// <summary>A short message at the bottom of the window (fades after a few seconds).</summary>
    public string? Toast { get => _toast; private set { Set(ref _toast, value); Raise(nameof(HasToast)); } }

    public bool HasToast => _toast is not null;

    public ICommand NavigateCommand { get; }

    public ICommand BackCommand { get; }

    public void Navigate(Page page)
    {
        if (page == _page && _back.Count == 0 && _rootPage == page)
        {
            return; // already there (a click after the selection change)
        }
        _back.Clear();
        _page = page;
        _rootPage = page;
        Raise(nameof(Page));
        Content = page switch
        {
            Page.MyApps => new MyAppsViewModel(this),
            Page.Updates => new UpdatesViewModel(this),
            Page.Settings => new SettingsViewModel(this),
            _ => Discover,
        };
        if (page == Page.Discover)
        {
            Discover.Refresh();
        }
    }

    public void Open(object viewModel)
    {
        _rootPage = null;
        _back.Push(Content);
        Content = viewModel;
    }

    public void OpenCatalogApp(CatalogApp app) => Open(new DetailsViewModel(this, app.Id, app, null));

    /// <summary>Opens an app page by key (catalog ID or own source).</summary>
    public void OpenApp(string key)
    {
        var tracked = Services.Apps.Get(key);
        var entry = Services.CatalogEntry(tracked?.CatalogId ?? key);
        if (entry is null && tracked is null)
        {
            return;
        }
        Open(new DetailsViewModel(this, key, entry, tracked));
    }

    public void GoBack()
    {
        if (_back.Count > 0)
        {
            Content = _back.Pop();
            if (_back.Count == 0)
            {
                _rootPage = _page;
            }
            if (Content is IRefreshable r)
            {
                r.Refresh();
            }
        }
    }

    public async Task<bool> AskAsync(string title, string text, string yes, string no, bool danger = false)
    {
        var (answer, _) = await AskWithCheckAsync(title, text, yes, no, null, danger);
        return answer;
    }

    public async Task<(bool Answer, bool Checked)> AskWithCheckAsync(string title, string text, string yes, string no, string? checkBox, bool danger = false)
    {
        while (Dialog is not null)
        {
            await Dialog.Result; // one question at a time
        }
        var dialog = new DialogViewModel(title, text, yes, no, checkBox, danger);
        Dialog = dialog;
        Activate?.Invoke();
        try
        {
            return (await dialog.Result, dialog.IsChecked);
        }
        finally
        {
            Dialog = null;
        }
    }

    public async void ShowToast(string message)
    {
        _toastCts?.Cancel();
        var cts = _toastCts = new CancellationTokenSource();
        Toast = message;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(6), cts.Token);
            Toast = null;
        }
        catch (TaskCanceledException)
        {
        }
    }

    public void RefreshCounts() => UpdateCount = Services.Apps.All.Count(a => a.UpdateAvailable && a.Monitored);

    private void UpdateOffline() => IsOffline = !NetworkInterface.GetIsNetworkAvailable();

    /// <summary>Handles a <c>reposhelf-windows:</c> link from a notification.</summary>
    public void HandleLink(string? uri)
    {
        switch (Notifications.ParseLink(uri))
        {
            case ("updates", _):
                Navigate(Page.Updates);
                break;
            case ("app", string key):
                Navigate(Page.MyApps);
                OpenApp(key);
                break;
        }
    }
}

public interface IRefreshable
{
    void Refresh();
}

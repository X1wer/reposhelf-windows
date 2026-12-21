// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RepoShelf.App.Localization;
using RepoShelf.Core.Apps;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.Util;

namespace RepoShelf.App.ViewModels;

/// <summary>One app on the home page or on "My apps": icon, name, one sentence, status.</summary>
public sealed class AppTileViewModel : ObservableObject
{
    private static readonly Color[] Palette =
    [
        Color.FromRgb(0x1E, 0x6F, 0xD9), Color.FromRgb(0x2E, 0x9E, 0x5B), Color.FromRgb(0xC2, 0x41, 0x2D),
        Color.FromRgb(0x8E, 0x44, 0xAD), Color.FromRgb(0xD8, 0x7C, 0x0B), Color.FromRgb(0x16, 0x8C, 0x9B),
    ];

    private ImageSource? _icon;

    public AppTileViewModel(MainViewModel main, string key, string name, string? summary, CatalogApp? entry, TrackedApp? tracked)
    {
        Key = key;
        Name = name;
        Summary = summary ?? string.Empty;
        Entry = entry;
        Tracked = tracked;
        Letter = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";
        LetterBrush = new SolidColorBrush(Palette[Math.Abs(StringComparer.Ordinal.GetHashCode(key)) % Palette.Length]);
        LetterBrush.Freeze();
        OpenCommand = new RelayCommand(() =>
        {
            if (entry is not null && tracked is null)
            {
                main.OpenCatalogApp(entry);
            }
            else
            {
                main.OpenApp(key);
            }
        });
        _ = LoadIconAsync(main.Services);
    }

    public string Key { get; }

    public string Name { get; }

    public string Summary { get; }

    public CatalogApp? Entry { get; }

    public TrackedApp? Tracked { get; }

    public string Letter { get; }

    public Brush LetterBrush { get; }

    public ImageSource? Icon { get => _icon; private set { Set(ref _icon, value); Raise(nameof(HasIcon)); } }

    public bool HasIcon => _icon is not null;

    public bool IsInstalled => Tracked?.IsInstalled ?? false;

    public bool HasUpdate => Tracked?.UpdateAvailable ?? false;

    public bool HasCriticalWarning => Tracked?.HasCriticalWarning ?? false;

    public string Status => HasCriticalWarning ? Loc.Get("Status_Warning")
        : HasUpdate ? Loc.Get("Status_Update")
        : IsInstalled ? Loc.F("Status_InstalledVersion", Tracked!.Installed!.Version)
        : Tracked is not null ? Loc.Get("Status_Followed") : string.Empty;

    public string LastChecked => Loc.F("MyApps_LastChecked", Loc.DateTime(Tracked?.LastChecked));

    /// <summary>"1.2 → 1.3" on the Updates page.</summary>
    public string VersionChange => Tracked?.Installed is { } i && Tracked.Latest is { } l ? $"{i.Version} → {l.Version ?? l.Tag}" : string.Empty;

    /// <summary>The progress of this app's installation (Updates page).</summary>
    public OperationState? Operation { get; set; }

    public ICommand OpenCommand { get; }

    private async Task LoadIconAsync(Services services)
    {
        byte[]? bytes = null;
        if (Entry?.IconSha256 is string sha)
        {
            bytes = await services.Icons.CatalogIconAsync(Entry.Id, sha, services.Catalog.IconUrl(Entry.Id), CancellationToken.None);
        }
        else if (Tracked?.Installed?.MainExecutable is string exe && Tracked.Installed.InstallDir is string dir)
        {
            Icon = IconFromExe(Path.Combine(dir, exe.Replace('/', '\\')));
            return;
        }
        Icon = bytes is null ? null : ImageFromBytes(bytes, 256);
    }

    public static ImageSource? ImageFromBytes(byte[] bytes, int decodeWidth)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = decodeWidth;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The program's own icon (for apps installed from a repository the user added).</summary>
    public static ImageSource? IconFromExe(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            using var icon = System.Drawing.Icon.ExtractIcon(path, 0, 256);
            if (icon is null)
            {
                return null;
            }
            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception e) when (e is IOException or ArgumentException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}

public sealed class CategoryOption
{
    public CategoryOption(string? id) => Id = id;

    public string? Id { get; }

    public string Label => Id is null ? Loc.Get("Discover_AllCategories") : Loc.Get("Category_" + Id);
}

public sealed class DiscoverViewModel : ObservableObject, IRefreshable
{
    private readonly MainViewModel _main;
    private string _query = string.Empty;
    private CategoryOption _category;

    public DiscoverViewModel(MainViewModel main)
    {
        _main = main;
        Categories = [new CategoryOption(null), .. CatalogCategories.All.Select(c => new CategoryOption(c))];
        _category = Categories[0];
        AddRepoCommand = new RelayCommand(() => main.Open(new AddRepoViewModel(main)));
        ClearCommand = new RelayCommand(() => Query = string.Empty);
        main.Services.Catalog.Changed += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Refresh);
        Loc.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Loc.Language))
            {
                Refresh();
            }
        };
        Refresh();
    }

    public ObservableCollection<AppTileViewModel> Tiles { get; } = [];

    public IReadOnlyList<CategoryOption> Categories { get; }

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

    public CategoryOption Category
    {
        get => _category;
        set
        {
            if (Set(ref _category, value ?? Categories[0]))
            {
                Refresh();
            }
        }
    }

    public bool IsEmpty => Tiles.Count == 0;

    public ICommand AddRepoCommand { get; }

    public ICommand ClearCommand { get; }

    public void Refresh()
    {
        var catalog = _main.Services.Catalog.Current;
        var apps = catalog?.Apps ?? [];
        var words = TextSafety.FoldForSearch(_query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lang = Loc.Instance.Language;
        var matches = apps
            .Where(a => _category.Id is null || a.Category == _category.Id)
            .Select(a => (App: a, Score: Score(a, words, lang)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.App.Name, StringComparer.Create(Loc.Instance.Culture, true))
            .Select(x => x.App);
        Tiles.Clear();
        foreach (var a in matches)
        {
            var tracked = _main.Services.Apps.Get(a.Id);
            Tiles.Add(new AppTileViewModel(_main, a.Id, a.Name, a.SummaryFor(lang), a, tracked));
        }
        Raise(nameof(IsEmpty));
    }

    /// <summary>0 = no match; name matches rank above keyword and description matches. Every word must match.</summary>
    internal static int Score(CatalogApp app, string[] words, string lang)
    {
        if (words.Length == 0)
        {
            return 1;
        }
        var name = TextSafety.FoldForSearch(app.Name);
        var rest = TextSafety.FoldForSearch(string.Join(' ', app.Keywords) + " " + (app.SummaryFor(lang) ?? string.Empty) + " " + app.RepositoryPath);
        var score = 1;
        foreach (var w in words)
        {
            if (name.StartsWith(w, StringComparison.Ordinal))
            {
                score += 30;
            }
            else if (name.Contains(w, StringComparison.Ordinal))
            {
                score += 20;
            }
            else if (rest.Contains(w, StringComparison.Ordinal))
            {
                score += 5;
            }
            else
            {
                return 0;
            }
        }
        return score;
    }
}

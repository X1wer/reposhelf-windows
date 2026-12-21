// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Markup;

namespace RepoShelf.App.Localization;

/// <summary>
/// The interface texts (English and Hungarian), switchable while the app runs. XAML uses <c>{l:T Key}</c>; code uses
/// <see cref="Get"/> and <see cref="F"/>.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static readonly string[] Languages = ["en", "hu"];

    private readonly Dictionary<string, Dictionary<string, string>> _all = [];
    private Dictionary<string, string> _current;
    private Dictionary<string, string> _fallback;

    private Loc()
    {
        foreach (var lang in Languages)
        {
            using var stream = typeof(Loc).Assembly.GetManifestResourceStream($"RepoShelf.App.Localization.Strings.{lang}.json")
                ?? throw new InvalidOperationException($"missing strings for {lang}");
            _all[lang] = JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
        }
        _fallback = _all["en"];
        _current = _fallback;
        Language = "en";
    }

    public static Loc Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Language { get; private set; }

    public CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en");

    public string this[string key] => _current.TryGetValue(key, out var s) ? s : _fallback.TryGetValue(key, out var f) ? f : key;

    /// <summary>"system", "hu" or "en".</summary>
    public void SetLanguage(string choice)
    {
        var lang = choice is "hu" or "en" ? choice : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "hu" ? "hu" : "en";
        Language = lang;
        _current = _all[lang];
        Culture = CultureInfo.GetCultureInfo(lang == "hu" ? "hu-HU" : "en-US");
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
    }

    public static string Get(string key) => Instance[key];

    public static string F(string key, params object?[] args) => string.Format(Instance.Culture, Instance[key], args);

    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return v.ToString(i == 0 ? "0" : "0.#", Instance.Culture) + " " + units[i];
    }

    public static string Date(DateTimeOffset? t) => t is null ? Get("Info_Unknown") : t.Value.ToLocalTime().ToString("d", Instance.Culture);

    public static string DateTime(DateTimeOffset? t) => t is null ? Get("MyApps_Never") : t.Value.ToLocalTime().ToString("g", Instance.Culture);

    public IReadOnlyCollection<string> Keys(string lang) => _all[lang].Keys;

    public string Raw(string lang, string key) => _all[lang][key];
}

/// <summary><c>{l:T Key}</c>: a text that follows the language setting.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class T : MarkupExtension
{
    public T(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}

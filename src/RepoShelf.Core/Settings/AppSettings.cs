// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.Settings;

public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

public enum TextWeight
{
    Normal,
    SemiBold,
    Bold,
}

/// <summary>Size of the app icons (home page, lists, app page) and of the navigation icons.</summary>
public enum IconSize
{
    Small,
    Medium,
    Large,
    ExtraLarge,
}

public enum CheckInterval
{
    Manual,
    Hours6,
    Hours12,
    Daily,
    Weekly,
}

/// <summary>The settings, with safe defaults (nothing is downloaded or installed without the user's choice).</summary>
public sealed class AppSettings
{
    public const double MinTextScale = 0.7;
    public const double MaxTextScale = 2.5;
    public const double TextScaleStep = 0.1;

    /// <summary>Text and controls zoom, 0.7–2.5 (smaller for big screens, larger for low vision).</summary>
    public double TextScale { get; set; } = 1.0;

    public TextWeight TextWeight { get; set; } = TextWeight.Normal;

    public IconSize IconSize { get; set; } = IconSize.Medium;

    public ThemeChoice Theme { get; set; } = ThemeChoice.System;

    /// <summary>"system", "hu" or "en".</summary>
    public string Language { get; set; } = "system";

    public CheckInterval CheckInterval { get; set; } = CheckInterval.Daily;

    public bool Notifications { get; set; } = true;

    /// <summary>
    /// Install updates in the background, but only when no window is needed: portable and MSIX apps that are not
    /// running and have no critical warning. Everything else is only reported.
    /// </summary>
    public bool AutoInstall { get; set; }

    public bool IncludePrereleases { get; set; }

    /// <summary>Offer a release only this many days after its publication (0 = at once).</summary>
    public int ReleaseDelayDays { get; set; }

    /// <summary>Ask before showing images in README files (they are loaded from third-party servers).</summary>
    public bool LoadReadmeImages { get; set; }

    /// <summary>Update RepoShelf itself from its GitHub repository; <c>null</c> = not asked yet.</summary>
    public bool? SelfUpdate { get; set; }

    /// <summary>Offer a desktop shortcut after installing an app.</summary>
    public bool DesktopShortcuts { get; set; } = true;

    public double ClampedTextScale => Math.Clamp(TextScale, MinTextScale, MaxTextScale);
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _path;

    public SettingsStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "settings.json");
        Current = AtomicFile.ReadJson<AppSettings>(_path, Options) ?? new AppSettings();
    }

    public AppSettings Current { get; private set; }

    public event EventHandler? Changed;

    public void Update(Action<AppSettings> change)
    {
        change(Current);
        AtomicFile.WriteJson(_path, Current, Options);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

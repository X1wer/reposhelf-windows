// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;
using RepoShelf.Core.Settings;

namespace RepoShelf.App;

/// <summary>
/// Applies the visual settings: text size (the whole content is zoomed, so buttons grow with their text), text
/// thickness, and light or dark colors. The app's own colors are chosen for strong contrast.
/// </summary>
public static class Appearance
{
    private static readonly Dictionary<string, (Color Light, Color Dark)> Palette = new()
    {
        ["RsWindowBrush"] = (Color.FromRgb(0xF4, 0xF6, 0xF9), Color.FromRgb(0x1C, 0x1C, 0x1E)),
        ["RsCardBrush"] = (Colors.White, Color.FromRgb(0x2B, 0x2B, 0x2E)),
        ["RsNavBrush"] = (Color.FromRgb(0xE8, 0xEC, 0xF2), Color.FromRgb(0x24, 0x24, 0x27)),
        ["RsBorderBrush"] = (Color.FromRgb(0xC8, 0xCE, 0xD8), Color.FromRgb(0x4A, 0x4A, 0x50)),
        ["RsTextBrush"] = (Color.FromRgb(0x11, 0x11, 0x14), Color.FromRgb(0xF5, 0xF5, 0xF7)),
        ["RsSubtleTextBrush"] = (Color.FromRgb(0x44, 0x4B, 0x55), Color.FromRgb(0xC2, 0xC6, 0xCE)),
        ["RsAccentBrush"] = (Color.FromRgb(0x0B, 0x5C, 0xC4), Color.FromRgb(0x4C, 0x9A, 0xFF)),
        ["RsAccentHoverBrush"] = (Color.FromRgb(0x09, 0x4C, 0xA3), Color.FromRgb(0x6B, 0xAE, 0xFF)),
        ["RsOnAccentBrush"] = (Colors.White, Color.FromRgb(0x0A, 0x0A, 0x0C)),
        ["RsSelectedNavBrush"] = (Color.FromRgb(0xD3, 0xE3, 0xFA), Color.FromRgb(0x1F, 0x3A, 0x5F)),
        ["RsCriticalBrush"] = (Color.FromRgb(0xB0, 0x1C, 0x1C), Color.FromRgb(0xFF, 0x8A, 0x80)),
        ["RsCriticalBackBrush"] = (Color.FromRgb(0xFD, 0xE7, 0xE7), Color.FromRgb(0x44, 0x1E, 0x1E)),
        ["RsCautionBrush"] = (Color.FromRgb(0x8A, 0x55, 0x00), Color.FromRgb(0xFF, 0xC8, 0x5C)),
        ["RsCautionBackBrush"] = (Color.FromRgb(0xFF, 0xF4, 0xD6), Color.FromRgb(0x42, 0x36, 0x16)),
        ["RsSuccessBrush"] = (Color.FromRgb(0x1B, 0x6E, 0x34), Color.FromRgb(0x7D, 0xD8, 0x95)),
        ["RsDisabledBrush"] = (Color.FromRgb(0xB8, 0xBE, 0xC8), Color.FromRgb(0x55, 0x55, 0x5B)),
        ["RsOverlayBrush"] = (Color.FromArgb(0x99, 0, 0, 0), Color.FromArgb(0xB3, 0, 0, 0)),
    };

    public static bool IsDark { get; private set; }

    public static void ApplyTheme(ThemeChoice choice)
    {
        IsDark = choice switch
        {
            ThemeChoice.Dark => true,
            ThemeChoice.Light => false,
            _ => SystemUsesDarkTheme(),
        };
        var app = Application.Current;
        app.ThemeMode = IsDark ? ThemeMode.Dark : ThemeMode.Light;
        foreach (var (key, (light, dark)) in Palette)
        {
            var brush = new SolidColorBrush(IsDark ? dark : light);
            brush.Freeze();
            app.Resources[key] = brush;
        }
    }

    public static void ApplyText(FrameworkElement root, Window window, AppSettings settings)
    {
        var scale = settings.ClampedTextScale;
        root.LayoutTransform = new ScaleTransform(scale, scale);
        var weight = settings.TextWeight switch
        {
            TextWeight.Bold => FontWeights.Bold,
            TextWeight.SemiBold => FontWeights.SemiBold,
            _ => FontWeights.Normal,
        };
        TextElement.SetFontWeight(window, weight);
        // Headings are always one step heavier than the body text.
        var resources = Application.Current.Resources;
        resources["RsHeadingWeight"] = settings.TextWeight == TextWeight.Normal ? FontWeights.SemiBold : FontWeights.Bold;
        resources["RsBodyWeight"] = weight;
        ApplyIconSize(settings.IconSize);
    }

    /// <summary>App icons (lists and app page), the tiles that hold them, and the navigation icons.</summary>
    public static void ApplyIconSize(IconSize size)
    {
        double icon = IconPixels(size);
        var resources = Application.Current.Resources;
        resources["RsIconSize"] = icon;
        resources["RsIconLetterSize"] = Math.Round(icon * 0.47);
        resources["RsTileWidth"] = 258 + icon;
        resources["RsDetailsIconSize"] = Math.Round(icon * 1.45);
        resources["RsDetailsLetterSize"] = Math.Round(icon * 0.67);
        resources["RsNavIconSize"] = size switch
        {
            IconSize.Small => 22.0,
            IconSize.Large => 36.0,
            IconSize.ExtraLarge => 44.0,
            _ => 28.0,
        };
    }

    public static double IconPixels(IconSize size) => size switch
    {
        IconSize.Small => 52,
        IconSize.Large => 104,
        IconSize.ExtraLarge => 144,
        _ => 72,
    };

    private static bool SystemUsesDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (System.Security.SecurityException)
        {
            return false;
        }
    }
}

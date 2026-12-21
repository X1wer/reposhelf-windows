// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
namespace RepoShelf.Core;

/// <summary>Where RepoShelf Windows keeps its data and the apps it installs (all per user, no administrator rights).</summary>
public sealed record AppPaths(string DataDir, string AppsDir, string StartMenuDir, string DesktopDir, string UninstallRegistryPath)
{
    public const string AppUserModelId = "X1wer.RepoShelfWindows";
    public const string ProductFolderName = "RepoShelf Windows";

    public string DownloadsDir => Path.Combine(DataDir, "downloads");

    public string CacheDir => Path.Combine(DataDir, "cache");

    public string HttpCacheDir => Path.Combine(CacheDir, "http");

    public string IconCacheDir => Path.Combine(CacheDir, "icons");

    public string BackupsDir => Path.Combine(DataDir, "backups");

    public string LogsDir => Path.Combine(DataDir, "logs");

    /// <summary>Where RepoShelf installs itself (single program file).</summary>
    public static string SelfInstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", ProductFolderName);

    public static string SelfInstallExe => Path.Combine(SelfInstallDir, "RepoShelf.exe");

    /// <summary>
    /// The default paths. <c>--data-dir</c> / <c>--apps-dir</c> (or <c>REPOSHELF_WINDOWS_DATA</c>) override them,
    /// for tests and for a portable copy.
    /// </summary>
    public static AppPaths Default(string? dataDirOverride = null, string? appsDirOverride = null)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var data = dataDirOverride ?? Environment.GetEnvironmentVariable("REPOSHELF_WINDOWS_DATA") ?? Path.Combine(local, ProductFolderName);
        var isTest = dataDirOverride is not null || Environment.GetEnvironmentVariable("REPOSHELF_WINDOWS_DATA") is not null;
        var apps = appsDirOverride ?? (isTest ? Path.Combine(data, "apps") : Path.Combine(local, "Programs", "RepoShelf Apps"));
        return new AppPaths(
            data,
            apps,
            isTest ? Path.Combine(data, "test-start-menu") : Platform.Shell.StartMenuProgramsDir,
            isTest ? Path.Combine(data, "test-desktop") : Platform.Shell.DesktopDir,
            isTest ? @"Software\RepoShelfWindowsTest\Uninstall" : Platform.UninstallRegistry.UninstallPath);
    }

    public void EnsureCreated()
    {
        foreach (var d in new[] { DataDir, AppsDir, DownloadsDir, HttpCacheDir, IconCacheDir, BackupsDir, LogsDir })
        {
            Directory.CreateDirectory(d);
        }
    }
}

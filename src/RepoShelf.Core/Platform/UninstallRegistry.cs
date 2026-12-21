// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.Win32;

namespace RepoShelf.Core.Platform;

/// <summary>An entry of Windows' list of installed programs (Settings → Apps → Installed apps).</summary>
public sealed record ArpEntry(
    string Hive,
    string View,
    string KeyName,
    string? DisplayName,
    string? DisplayVersion,
    string? Publisher,
    string? InstallLocation,
    string? UninstallString,
    string? QuietUninstallString,
    bool SystemComponent)
{
    /// <summary>Stable reference used to find the entry again ("HKCU|64|{key}").</summary>
    public string Reference => $"{Hive}|{View}|{KeyName}";
}

/// <summary>
/// Reads and writes the "Uninstall" registry entries. RepoShelf registers its portable apps under the current user
/// (no administrator rights), so they appear in Windows' list of installed apps and can be removed from there too.
/// </summary>
public sealed class UninstallRegistry
{
    public const string UninstallPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    private readonly string _ownPath;

    /// <param name="ownPath">The registry path for RepoShelf's own entries (tests use a different one).</param>
    public UninstallRegistry(string ownPath = UninstallPath) => _ownPath = ownPath;

    public static string OwnKeyName(string appKey) => "RepoShelf.Windows." + appKey;

    public void Register(string appKey, string displayName, string version, string? publisher, string installLocation,
        string displayIcon, string uninstallCommand, string? aboutUrl, long estimatedSizeBytes)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"{_ownPath}\{OwnKeyName(appKey)}", writable: true);
        key.SetValue("DisplayName", displayName);
        key.SetValue("DisplayVersion", version);
        if (publisher is not null)
        {
            key.SetValue("Publisher", publisher);
        }
        key.SetValue("InstallLocation", installLocation);
        key.SetValue("DisplayIcon", displayIcon);
        key.SetValue("UninstallString", uninstallCommand);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)Math.Clamp(estimatedSizeBytes / 1024, 0, int.MaxValue), RegistryValueKind.DWord);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));
        key.SetValue("Comments", "Installed with RepoShelf Windows");
        if (aboutUrl is not null)
        {
            key.SetValue("URLInfoAbout", aboutUrl);
        }
    }

    /// <summary>
    /// When RepoShelf itself is removed, the apps it installed stay: their "Uninstall" entry is changed to a plain
    /// command that deletes the app's folder, its shortcuts and the entry, without RepoShelf.
    /// </summary>
    public static void MakeStandalone(string appKey, string installDir, IEnumerable<string?> shortcuts, string ownPath = UninstallPath)
    {
        var keyPath = $@"{ownPath}\{OwnKeyName(appKey)}";
        using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
        if (key is null || installDir.Contains('"', StringComparison.Ordinal))
        {
            return;
        }
        var links = string.Join(' ', shortcuts.OfType<string>().Where(s => !s.Contains('"', StringComparison.Ordinal)).Select(s => $"\"{s}\""));
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var command = $"\"{cmd}\" /c rd /s /q \"{installDir}\"" + (links.Length > 0 ? $" & del /f /q {links}" : string.Empty)
            + $" & reg delete \"HKCU\\{keyPath}\" /f";
        key.SetValue("UninstallString", command);
        key.SetValue("Comments", "Installed with RepoShelf Windows (removed)");
    }

    public void Unregister(string appKey) =>
        Registry.CurrentUser.DeleteSubKeyTree($@"{_ownPath}\{OwnKeyName(appKey)}", throwOnMissingSubKey: false);

    public bool IsRegistered(string appKey)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{_ownPath}\{OwnKeyName(appKey)}");
        return key is not null;
    }

    /// <summary>All entries of the machine and the current user (both registry views).</summary>
    public static IReadOnlyList<ArpEntry> Snapshot()
    {
        var list = new List<ArpEntry>();
        foreach (var (hive, hiveName) in new[] { (RegistryHive.LocalMachine, "HKLM"), (RegistryHive.CurrentUser, "HKCU") })
        {
            foreach (var (view, viewName) in new[] { (RegistryView.Registry64, "64"), (RegistryView.Registry32, "32") })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var uninstall = baseKey.OpenSubKey(UninstallPath);
                    if (uninstall is null)
                    {
                        continue;
                    }
                    foreach (var name in uninstall.GetSubKeyNames())
                    {
                        using var k = uninstall.OpenSubKey(name);
                        if (k is null)
                        {
                            continue;
                        }
                        list.Add(Read(hiveName, viewName, name, k));
                    }
                }
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                }
            }
        }
        // HKCU is shared between the two views on 64-bit Windows: drop the duplicates.
        return list.DistinctBy(e => $"{e.Hive}|{(e.Hive == "HKCU" ? "64" : e.View)}|{e.KeyName}").ToList();
    }

    public static ArpEntry? Find(string reference)
    {
        var parts = reference.Split('|', 3);
        if (parts.Length != 3)
        {
            return null;
        }
        var hive = parts[0] == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
        var view = parts[1] == "32" ? RegistryView.Registry32 : RegistryView.Registry64;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var k = baseKey.OpenSubKey($@"{UninstallPath}\{parts[2]}");
            return k is null ? null : Read(parts[0], parts[1], parts[2], k);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>The entry that an installer added or changed (compares two snapshots).</summary>
    public static ArpEntry? Changed(IReadOnlyList<ArpEntry> before, IReadOnlyList<ArpEntry> after, string appName)
    {
        var old = before.ToDictionary(e => e.Reference, StringComparer.OrdinalIgnoreCase);
        var changed = after.Where(e => !e.SystemComponent && e.DisplayName is not null
            && (!old.TryGetValue(e.Reference, out var o) || o.DisplayVersion != e.DisplayVersion)).ToList();
        if (changed.Count <= 1)
        {
            return changed.FirstOrDefault();
        }
        var folded = Util.TextSafety.FoldForSearch(appName);
        return changed.FirstOrDefault(e => Util.TextSafety.FoldForSearch(e.DisplayName!).Contains(folded, StringComparison.Ordinal))
            ?? changed[0];
    }

    private static ArpEntry Read(string hive, string view, string name, RegistryKey k) => new(
        hive, view, name,
        k.GetValue("DisplayName") as string,
        k.GetValue("DisplayVersion") as string,
        k.GetValue("Publisher") as string,
        k.GetValue("InstallLocation") as string,
        k.GetValue("UninstallString") as string,
        k.GetValue("QuietUninstallString") as string,
        k.GetValue("SystemComponent") is int sc && sc == 1);
}

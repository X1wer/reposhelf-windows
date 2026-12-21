// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using RepoShelf.Core.Util;

namespace RepoShelf.Core.Install;

public sealed record PortableCommitResult(int Added, int Replaced, int Removed, int KeptUserChanges, IReadOnlyList<string> ReplacedUserChanges, string? BackupDir);

/// <summary>
/// Installs and updates portable apps in the user's own folder, without administrator rights.
/// <para>
/// An update is applied file by file on top of the existing folder, so that settings and data the app keeps next to
/// itself survive: files the app's package never contained are not touched; a packaged file the user (or the app)
/// changed is kept if the new version ships it unchanged, otherwise it is replaced and the changed copy is kept in a
/// backup. Every step is journaled and undone if anything fails, so a half-updated app is never left behind.
/// </para>
/// </summary>
public sealed class PortableInstaller
{
    private readonly string _appsRoot;
    private readonly string _backupRoot;

    public PortableInstaller(string appsRoot, string backupRoot)
    {
        _appsRoot = appsRoot;
        _backupRoot = backupRoot;
    }

    public string AppDir(string key) => Path.Combine(_appsRoot, key);

    public string StagingDir(string key) => Path.Combine(_appsRoot, ".staging", key + "-" + Guid.NewGuid().ToString("N")[..8]);

    /// <summary>Moves the staged files into the app folder.</summary>
    /// <param name="key">The app's folder name (catalog ID or own-source key).</param>
    /// <param name="stagingDir">Unpacked new version.</param>
    /// <param name="newManifest">Relative path → SHA-256 of the new version.</param>
    /// <param name="oldManifest">The manifest of the installed version, or <c>null</c> for a first installation.</param>
    public PortableCommitResult Commit(string key, string stagingDir, IReadOnlyDictionary<string, string> newManifest, IReadOnlyDictionary<string, string>? oldManifest)
    {
        var appDir = Path.GetFullPath(AppDir(key));
        var appRoot = appDir.TrimEnd('\\') + "\\";
        var stageRoot = Path.GetFullPath(stagingDir).TrimEnd('\\') + "\\";
        var backupDir = Path.Combine(_backupRoot, key, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
        var backupRoot = Path.GetFullPath(backupDir).TrimEnd('\\') + "\\";
        oldManifest ??= new Dictionary<string, string>();
        Directory.CreateDirectory(appDir);

        var journal = new List<Action>(); // undo steps, newest last
        int added = 0, replaced = 0, removed = 0, kept = 0;
        var replacedUser = new List<string>();
        var backupUsed = false;

        string Target(string rel) => SafeCombine(appRoot, rel);

        void BackupThenRemove(string rel)
        {
            var current = Target(rel);
            var backup = SafeCombine(backupRoot, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.Move(current, backup);
            backupUsed = true;
            journal.Add(() => File.Move(backup, current, overwrite: true));
        }

        void Place(string rel)
        {
            var source = SafeCombine(stageRoot, rel);
            var target = Target(rel);
            var dir = Path.GetDirectoryName(target)!;
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.Move(source, target);
            journal.Add(() => File.Move(target, source, overwrite: true));
        }

        try
        {
            // 1. Files of the old version that the new one no longer ships.
            foreach (var (rel, oldHash) in oldManifest)
            {
                if (newManifest.ContainsKey(rel))
                {
                    continue;
                }
                var target = Target(rel);
                if (!File.Exists(target))
                {
                    continue;
                }
                if (HashOrNull(target) == oldHash)
                {
                    BackupThenRemove(rel);
                    removed++;
                }
                else
                {
                    kept++; // changed by the user or the app: probably settings, keep it
                }
            }

            // 2. Files of the new version.
            foreach (var (rel, newHash) in newManifest)
            {
                var target = Target(rel);
                if (!File.Exists(target))
                {
                    Place(rel);
                    added++;
                    continue;
                }
                var currentHash = HashOrNull(target);
                if (currentHash == newHash)
                {
                    continue; // already the new content
                }
                oldManifest.TryGetValue(rel, out var oldHash);
                var userChanged = oldHash is not null && currentHash != oldHash;
                if (userChanged && oldHash == newHash)
                {
                    kept++; // the package did not change it; keep the user's version
                    continue;
                }
                BackupThenRemove(rel);
                Place(rel);
                replaced++;
                if (userChanged || oldHash is null)
                {
                    replacedUser.Add(rel);
                }
            }
        }
        catch (Exception)
        {
            for (var i = journal.Count - 1; i >= 0; i--)
            {
                try
                {
                    journal[i]();
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            throw;
        }

        TryDeleteDirectory(stagingDir);
        // Only the newest backup of an app is kept.
        var appBackups = Path.Combine(_backupRoot, key);
        if (Directory.Exists(appBackups))
        {
            foreach (var old in Directory.GetDirectories(appBackups).Where(d => !string.Equals(Path.GetFullPath(d).TrimEnd('\\') + "\\", backupRoot, StringComparison.OrdinalIgnoreCase)))
            {
                TryDeleteDirectory(old);
            }
        }
        return new PortableCommitResult(added, replaced, removed, kept, replacedUser, backupUsed ? backupDir : null);
    }

    /// <summary>
    /// Removes an app's folder. Files the package installed are deleted; with <paramref name="removeUserData"/> the
    /// rest (settings, data) goes to the Recycle Bin instead of being deleted for good.
    /// </summary>
    public void Uninstall(string key, IReadOnlyDictionary<string, string>? manifest, bool removeUserData, Action<string>? sendToRecycleBin)
    {
        var appDir = Path.GetFullPath(AppDir(key));
        var appRoot = appDir.TrimEnd('\\') + "\\";
        if (!Directory.Exists(appDir))
        {
            return;
        }
        if (manifest is not null)
        {
            foreach (var (rel, hash) in manifest)
            {
                var target = SafeCombine(appRoot, rel);
                if (File.Exists(target) && (removeUserData || HashOrNull(target) == hash))
                {
                    File.Delete(target);
                }
            }
        }
        RemoveEmptyDirectories(appDir);
        if (Directory.Exists(appDir))
        {
            if (removeUserData)
            {
                if (sendToRecycleBin is not null)
                {
                    sendToRecycleBin(appDir);
                }
                else
                {
                    Directory.Delete(appDir, recursive: true);
                }
            }
        }
        var backups = Path.Combine(_backupRoot, key);
        TryDeleteDirectory(backups);
    }

    /// <summary>The package's files that differ from what was installed (for "repair" and diagnostics).</summary>
    public IReadOnlyList<string> ModifiedFiles(string key, IReadOnlyDictionary<string, string> manifest)
    {
        var appRoot = Path.GetFullPath(AppDir(key)).TrimEnd('\\') + "\\";
        return manifest.Where(kv => HashOrNull(SafeCombine(appRoot, kv.Key)) != kv.Value).Select(kv => kv.Key).ToList();
    }

    internal static string SafeCombine(string rootWithSlash, string rel)
    {
        var full = Path.GetFullPath(Path.Combine(rootWithSlash, rel.Replace('/', '\\')));
        if (!full.StartsWith(rootWithSlash, StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageException("Unsafe path.");
        }
        return full;
    }

    private static string? HashOrNull(string path)
    {
        try
        {
            return File.Exists(path) ? Hashing.Sha256HexOfFile(path) : null;
        }
        catch (IOException)
        {
            return "locked";
        }
        catch (UnauthorizedAccessException)
        {
            return "locked";
        }
    }

    private static void RemoveEmptyDirectories(string dir)
    {
        if (!Directory.Exists(dir))
        {
            return;
        }
        foreach (var sub in Directory.GetDirectories(dir))
        {
            RemoveEmptyDirectories(sub);
        }
        if (!Directory.EnumerateFileSystemEntries(dir).Any())
        {
            try
            {
                Directory.Delete(dir);
            }
            catch (IOException)
            {
            }
        }
    }

    public static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

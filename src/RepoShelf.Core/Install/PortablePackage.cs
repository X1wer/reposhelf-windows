// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO.Compression;
using System.Security.Cryptography;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.Install;

public sealed class PackageException : Exception
{
    public PackageException(string message) : base(message)
    {
    }
}

/// <summary>The checked content of a portable package.</summary>
public sealed record PackageLayout(
    bool IsSingleExe,
    string? StripPrefix,
    IReadOnlyList<(string EntryName, string RelativePath, long Length)> Files,
    string MainExecutable,
    long TotalBytes);

/// <summary>
/// Portable packages (zip archives or a single program file). Every entry name is checked before anything is written:
/// no absolute paths, no <c>..</c>, no drive letters or alternate data streams, no reserved device names, no duplicates,
/// and size limits against "zip bombs". Entry names with backslashes (written by some Windows tools) are accepted and
/// read as folder separators.
/// </summary>
public static class PortablePackage
{
    public const int MaxEntries = 50_000;
    public const long MaxTotalBytes = 16L * 1024 * 1024 * 1024;
    public const int MaxRelativePath = 240;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "CONIN$", "CONOUT$",
    };

    private static readonly char[] InvalidChars = ['<', '>', ':', '"', '|', '?', '*'];

    /// <summary>A normalized relative path, or <c>null</c> if the name is not safe.</summary>
    public static string? NormalizeEntryName(string name)
    {
        var n = name.Replace('\\', '/');
        if (n.Length == 0 || n.StartsWith('/') || n.Contains(':', StringComparison.Ordinal))
        {
            return null;
        }
        var isDir = n.EndsWith('/');
        var segments = n.TrimEnd('/').Split('/');
        foreach (var s in segments)
        {
            if (s.Length == 0 || s is "." or ".." || s.EndsWith('.') || s.EndsWith(' ') || s.StartsWith(' ')
                || s.IndexOfAny(InvalidChars) >= 0 || s.Any(c => c < 0x20 || c == 0x7F))
            {
                return null;
            }
            var stem = s.Split('.')[0];
            if (Reserved.Contains(stem))
            {
                return null;
            }
        }
        var rel = string.Join('/', segments);
        return rel.Length > MaxRelativePath ? null : rel + (isDir ? "/" : string.Empty);
    }

    public static PackageLayout InspectZip(string zipPath, string? executableHint, string appName, string repoName)
    {
        ZipArchive zip;
        try
        {
            zip = ZipFile.OpenRead(zipPath);
        }
        catch (InvalidDataException)
        {
            throw new PackageException("The archive is damaged or not a zip file.");
        }
        using (zip)
        {
            if (zip.Entries.Count > MaxEntries)
            {
                throw new PackageException("The archive has too many files.");
            }
            var files = new List<(string EntryName, string Rel, long Length)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var e in zip.Entries)
            {
                var rel = NormalizeEntryName(e.FullName) ?? throw new PackageException($"Unsafe file name in the archive: {Shorten(e.FullName)}");
                if (rel.EndsWith('/'))
                {
                    continue;
                }
                if (!seen.Add(rel))
                {
                    throw new PackageException($"Duplicate file in the archive: {Shorten(rel)}");
                }
                if (e.Length < 0 || e.Length > MaxTotalBytes)
                {
                    throw new PackageException("A file in the archive is too large.");
                }
                // Suspicious compression ratio of a big entry ("zip bomb").
                if (e.Length > 256L * 1024 * 1024 && e.CompressedLength > 0 && e.Length / e.CompressedLength > 1000)
                {
                    throw new PackageException("The archive looks like a decompression bomb.");
                }
                total += e.Length;
                if (total > MaxTotalBytes)
                {
                    throw new PackageException("The archive is too large when unpacked.");
                }
                files.Add((e.FullName, rel, e.Length));
            }
            if (files.Count == 0)
            {
                throw new PackageException("The archive is empty.");
            }
            // A single common top-level folder ("App-1.2/…") is removed.
            string? prefix = null;
            var first = files[0].Rel;
            var slash = first.IndexOf('/', StringComparison.Ordinal);
            if (slash > 0)
            {
                var candidate = first[..(slash + 1)];
                if (files.All(f => f.Rel.StartsWith(candidate, StringComparison.OrdinalIgnoreCase)))
                {
                    prefix = candidate;
                }
            }
            var stripped = files.Select(f => (f.EntryName, Rel: prefix is null ? f.Rel : f.Rel[prefix.Length..], f.Length)).ToList();
            var exe = FindMainExecutable(stripped.Select(f => f.Rel).ToList(), executableHint, appName, repoName)
                ?? throw new PackageException("No program (.exe) was found in the archive.");
            return new PackageLayout(false, prefix, stripped, exe, total);
        }
    }

    public static PackageLayout SingleExe(string path, string fileName)
    {
        var rel = NormalizeEntryName(fileName);
        if (rel is null || rel.Contains('/', StringComparison.Ordinal) || !rel.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageException("Unsafe file name.");
        }
        var length = new FileInfo(path).Length;
        return new PackageLayout(true, null, [(fileName, rel, length)], rel, length);
    }

    internal static string? FindMainExecutable(IReadOnlyList<string> files, string? hint, string appName, string repoName)
    {
        if (hint is not null)
        {
            return files.FirstOrDefault(f => string.Equals(f, hint, StringComparison.OrdinalIgnoreCase));
        }
        static bool IsHelper(string file)
        {
            var n = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            return n.StartsWith("unins", StringComparison.Ordinal) || n.StartsWith("uninstall", StringComparison.Ordinal)
                || n.StartsWith("update", StringComparison.Ordinal) || n.Contains("crash", StringComparison.Ordinal)
                || n.Contains("helper", StringComparison.Ordinal) || n.StartsWith("vc_redist", StringComparison.Ordinal)
                || n is "gup" or "elevate" or "setup" or "installer";
        }
        var exes = files.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !IsHelper(f)).ToList();
        var names = new[] { Fold(appName), Fold(repoName) }.Where(n => n.Length > 0).ToArray();
        foreach (var depth in new[] { 0, 1 })
        {
            var level = exes.Where(f => f.Count(c => c == '/') == depth).ToList();
            var named = level.FirstOrDefault(f => names.Contains(Fold(Path.GetFileNameWithoutExtension(f))))
                ?? level.FirstOrDefault(f => names.Any(n => Fold(Path.GetFileNameWithoutExtension(f)).StartsWith(n, StringComparison.Ordinal)
                    || n.StartsWith(Fold(Path.GetFileNameWithoutExtension(f)), StringComparison.Ordinal)));
            if (named is not null)
            {
                return named;
            }
            if (level.Count == 1)
            {
                return level[0];
            }
        }
        return null;
    }

    private static string Fold(string s) => new(TextSafety.FoldForSearch(s).Where(char.IsLetterOrDigit).ToArray());

    /// <summary>
    /// Unpacks the package into an empty staging folder and returns the manifest (relative path → SHA-256).
    /// </summary>
    public static Dictionary<string, string> Extract(string packagePath, PackageLayout layout, string stagingDir, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(stagingDir);
        var root = Path.GetFullPath(stagingDir).TrimEnd('\\') + "\\";
        var manifest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (layout.IsSingleExe)
        {
            var target = Path.Combine(root, layout.MainExecutable);
            File.Copy(packagePath, target);
            manifest[layout.MainExecutable] = Hashing.Sha256HexOfFile(target);
            return manifest;
        }
        using var zip = ZipFile.OpenRead(packagePath);
        var byName = zip.Entries.GroupBy(e => e.FullName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        long done = 0;
        foreach (var (entryName, rel, length) in layout.Files)
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.GetFullPath(Path.Combine(root, rel.Replace('/', '\\')));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new PackageException("Unsafe file name in the archive.");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var entry = byName[entryName];
            using (var input = entry.Open())
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[1 << 16];
                long written = 0;
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    written += read;
                    if (written > length)
                    {
                        throw new PackageException("A file in the archive is larger than declared.");
                    }
                    output.Write(buffer, 0, read);
                    sha.AppendData(buffer, 0, read);
                }
                if (written != length)
                {
                    throw new PackageException("A file in the archive is damaged.");
                }
                manifest[rel] = Convert.ToHexStringLower(sha.GetHashAndReset());
            }
            try
            {
                File.SetLastWriteTime(target, entry.LastWriteTime.DateTime);
            }
            catch (ArgumentOutOfRangeException)
            {
            }
            done += length;
            progress?.Report(layout.TotalBytes == 0 ? 1 : (double)done / layout.TotalBytes);
        }
        return manifest;
    }

    private static string Shorten(string s) => s.Length > 80 ? s[..80] + "…" : s;
}

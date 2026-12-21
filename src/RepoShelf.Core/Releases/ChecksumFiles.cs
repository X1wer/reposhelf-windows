// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using System.Text.RegularExpressions;
using RepoShelf.Core.GitHub;

namespace RepoShelf.Core.Releases;

/// <summary>
/// Checksum files published next to release files (<c>SHA256SUMS</c>, <c>checksums.txt</c>, <c>&lt;file&gt;.sha256</c>…).
/// They are a second, independent source for the expected SHA-256, besides the digest GitHub computes on upload.
/// </summary>
public static partial class ChecksumFiles
{
    public const int MaxBytes = 64 * 1024;

    [GeneratedRegex(@"^\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$")]
    private static partial Regex GnuLine();

    [GeneratedRegex(@"^\s*SHA256\s*\((.+)\)\s*=\s*([0-9a-fA-F]{64})\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex BsdLine();

    [GeneratedRegex(@"^\s*([0-9a-fA-F]{64})\s*$")]
    private static partial Regex BareLine();

    /// <summary>The checksum files of a release that may mention the given file, most specific first.</summary>
    public static IReadOnlyList<GitHubAsset> For(GitHubRelease release, GitHubAsset target)
    {
        var specific = release.Assets.Where(a =>
            string.Equals(a.Name, target.Name + ".sha256", StringComparison.OrdinalIgnoreCase)
            || string.Equals(a.Name, target.Name + ".sha256sum", StringComparison.OrdinalIgnoreCase));
        var general = release.Assets.Where(a =>
        {
            var n = a.Name.ToLowerInvariant();
            return n is "sha256sums" or "sha256sums.txt" or "checksums.txt" or "checksums.sha256" or "sha256sum.txt" or "hashes.txt"
                || (n.EndsWith(".sha256", StringComparison.Ordinal) && n.Contains("checksum", StringComparison.Ordinal))
                || n.EndsWith("sha256sums", StringComparison.Ordinal) || n.EndsWith("sha256sums.txt", StringComparison.Ordinal);
        });
        return specific.Concat(general).Where(a => a.Size is > 0 and <= MaxBytes).DistinctBy(a => a.Id).ToList();
    }

    /// <summary>The SHA-256 for <paramref name="fileName"/> in the checksum file, or <c>null</c> if it is not listed.</summary>
    public static string? Find(byte[] content, string fileName, bool fileIsSpecific)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            var gnu = GnuLine().Match(line);
            if (gnu.Success && NameMatches(gnu.Groups[2].Value, fileName))
            {
                return gnu.Groups[1].Value.ToLowerInvariant();
            }
            var bsd = BsdLine().Match(line);
            if (bsd.Success && NameMatches(bsd.Groups[1].Value, fileName))
            {
                return bsd.Groups[2].Value.ToLowerInvariant();
            }
        }
        // "<file>.sha256" with only the digest in it.
        if (fileIsSpecific && lines.Length == 1 && BareLine().Match(lines[0].TrimEnd('\r')) is { Success: true } bare)
        {
            return bare.Groups[1].Value.ToLowerInvariant();
        }
        return null;
    }

    private static bool NameMatches(string listed, string fileName)
    {
        var name = listed.Trim().TrimStart('*').Replace('\\', '/');
        var slash = name.LastIndexOf('/');
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }
        return string.Equals(name, fileName, StringComparison.Ordinal);
    }
}

// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.GitHub;

namespace RepoShelf.Core.Releases;

public enum CpuArch
{
    /// <summary>No architecture in the file name.</summary>
    Neutral,
    X64,
    Arm64,
    X86,
}

/// <summary>A release file that RepoShelf Windows could install.</summary>
public sealed record AssetCandidate(GitHubAsset Asset, InstallType Type, CpuArch Arch)
{
    /// <summary>True if this file type may show a Windows prompt (administrator rights) or its own wizard.</summary>
    public bool MayNeedWindowsPrompt => Type is InstallType.Msi or InstallType.Exe;
}

/// <summary>Classifies release files by name (docs/SCHEMA.md, "Release file types").</summary>
public static partial class AssetClassifier
{
    [GeneratedRegex(@"(?<![a-z0-9])(linux|mac|macos|macosx|osx|darwin|android|ios|freebsd|openbsd|netbsd|apple|universal2)(?![a-z0-9])")]
    private static partial Regex OtherPlatformRegex();

    [GeneratedRegex(@"(?<![a-z0-9])(src|source|sources)(?![a-z0-9])")]
    private static partial Regex SourceRegex();

    [GeneratedRegex(@"(?<![a-z0-9])(arm64|aarch64|arm64ec)(?![a-z0-9])")]
    private static partial Regex Arm64Regex();

    [GeneratedRegex(@"(?<![a-z0-9])(x64|amd64|win64|x86_64|x86-64|x8664|64bit|64-bit)(?![a-z0-9])")]
    private static partial Regex X64Regex();

    [GeneratedRegex(@"(?<![a-z0-9])(x86|win32|i386|i686|ia32|32bit|32-bit)(?![a-z0-9])")]
    private static partial Regex X86Regex();

    [GeneratedRegex(@"(?<![a-z0-9])portable(?![a-z0-9])")]
    private static partial Regex PortableRegex();

    private static readonly string[] ExcludedSuffixes =
    [
        ".apk", ".aab", ".dmg", ".pkg", ".deb", ".rpm", ".appimage", ".flatpak", ".snap", ".tar.gz", ".tgz", ".tar.xz",
        ".tar.bz2", ".tar.zst", ".7z", ".rar", ".sig", ".asc", ".minisig", ".sha1", ".sha256", ".sha512", ".md5", ".txt",
        ".json", ".yml", ".yaml", ".xml", ".pdb", ".sym", ".blockmap", ".nupkg", ".whl", ".jar", ".pem", ".crt", ".cer",
    ];

    public static AssetCandidate? Classify(GitHubAsset asset)
    {
        var name = asset.Name.ToLowerInvariant();
        if (asset.Size <= 0 || ExcludedSuffixes.Any(s => name.EndsWith(s, StringComparison.Ordinal)) || OtherPlatformRegex().IsMatch(name))
        {
            return null;
        }
        InstallType type;
        if (name.EndsWith(".msix", StringComparison.Ordinal) || name.EndsWith(".msixbundle", StringComparison.Ordinal)
            || name.EndsWith(".appx", StringComparison.Ordinal) || name.EndsWith(".appxbundle", StringComparison.Ordinal))
        {
            type = InstallType.Msix;
        }
        else if (name.EndsWith(".msi", StringComparison.Ordinal))
        {
            type = InstallType.Msi;
        }
        else if (name.EndsWith(".zip", StringComparison.Ordinal))
        {
            if (SourceRegex().IsMatch(name) || name.Contains("symbols", StringComparison.Ordinal) || name.Contains("debug", StringComparison.Ordinal))
            {
                return null;
            }
            type = InstallType.Portable;
        }
        else if (name.EndsWith(".exe", StringComparison.Ordinal))
        {
            type = PortableRegex().IsMatch(name) ? InstallType.Portable : InstallType.Exe;
        }
        else
        {
            return null;
        }
        return new AssetCandidate(asset, type, ArchOf(name));
    }

    public static CpuArch ArchOf(string lowerName)
    {
        if (Arm64Regex().IsMatch(lowerName))
        {
            return CpuArch.Arm64;
        }
        if (X64Regex().IsMatch(lowerName))
        {
            return CpuArch.X64;
        }
        return X86Regex().IsMatch(lowerName) ? CpuArch.X86 : CpuArch.Neutral;
    }

    public static CpuArch MachineArch => RuntimeInformation.OSArchitecture switch
    {
        Architecture.Arm64 => CpuArch.Arm64,
        Architecture.X86 => CpuArch.X86,
        _ => CpuArch.X64,
    };
}

/// <summary>Chooses the release file to install.</summary>
public static class AssetSelector
{
    /// <summary>How well an architecture fits the computer; 0 = cannot run.</summary>
    public static int ArchScore(CpuArch file, CpuArch machine) => (machine, file) switch
    {
        (_, CpuArch.Neutral) => 2,
        (CpuArch.X64, CpuArch.X64) => 3,
        (CpuArch.X64, CpuArch.X86) => 1,
        (CpuArch.Arm64, CpuArch.Arm64) => 3,
        (CpuArch.Arm64, CpuArch.X64) => 1, // x64 emulation on Windows 11 ARM
        (CpuArch.Arm64, CpuArch.X86) => 1,
        (CpuArch.X86, CpuArch.X86) => 3,
        _ => 0,
    };

    /// <summary>Fewer Windows prompts first: portable, then MSIX, then MSI, then installer programs.</summary>
    public static int TypeScore(InstallType type) => type switch
    {
        InstallType.Portable => 4,
        InstallType.Msix => 3,
        InstallType.Msi => 2,
        _ => 1,
    };

    /// <summary>The installable candidates of a release, best first.</summary>
    public static IReadOnlyList<AssetCandidate> Candidates(GitHubRelease release, CatalogApp? entry, CpuArch machine)
    {
        Regex? filter = entry?.AssetFilter is string f ? AssetFilterSyntax.CompileOrNull(f) : null;
        if (entry?.AssetFilter is not null && filter is null)
        {
            return [];
        }
        return release.Assets
            .Select(AssetClassifier.Classify)
            .OfType<AssetCandidate>()
            .Where(c => filter is null || AssetFilterSyntax.Matches(filter, c.Asset.Name))
            .Where(c => entry?.InstallType is null || c.Type == entry.InstallType)
            .Where(c => ArchScore(c.Arch, machine) > 0)
            .OrderByDescending(c => ArchScore(c.Arch, machine))
            .ThenByDescending(c => TypeScore(c.Type))
            .ThenBy(c => c.Asset.Name, StringComparer.Ordinal)
            .ToList();
    }

    public static AssetCandidate? Best(GitHubRelease release, CatalogApp? entry, CpuArch machine) =>
        Candidates(release, entry, machine).FirstOrDefault();
}

/// <summary>Chooses the release to offer.</summary>
public static class ReleasePicker
{
    /// <summary>
    /// The newest release (by publication time) that is not a draft, is a pre-release only if allowed, is older than
    /// the optional delay, and has an installable file for this computer.
    /// </summary>
    public static (GitHubRelease Release, AssetCandidate Asset)? Latest(
        IEnumerable<GitHubRelease> releases, CatalogApp? entry, bool includePrereleases, TimeSpan delay, DateTimeOffset now, CpuArch machine)
    {
        foreach (var r in releases.Where(r => !r.Draft).OrderByDescending(r => r.PublishedAt ?? DateTimeOffset.MinValue))
        {
            if (r.Prerelease && !includePrereleases)
            {
                continue;
            }
            if (delay > TimeSpan.Zero && r.PublishedAt is DateTimeOffset p && now - p < delay)
            {
                continue;
            }
            var best = AssetSelector.Best(r, entry, machine);
            if (best is not null)
            {
                return (r, best);
            }
        }
        return null;
    }
}

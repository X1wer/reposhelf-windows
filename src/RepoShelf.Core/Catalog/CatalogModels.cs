// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
namespace RepoShelf.Core.Catalog;

/// <summary>How a release file is installed (docs/SCHEMA.md, "Release file types").</summary>
public enum InstallType
{
    /// <summary>A zip archive or a stand-alone program, copied into the user's own folder.</summary>
    Portable,
    /// <summary>An MSIX/APPX package, installed with Windows' package manager for the current user.</summary>
    Msix,
    /// <summary>A Windows Installer package.</summary>
    Msi,
    /// <summary>An installer program (Inno Setup, NSIS, WiX Burn or unknown).</summary>
    Exe,
}

/// <summary>An expected Authenticode publisher: Common Name and, optionally, Organization of the signing certificate.</summary>
public sealed record CatalogSigner(string Cn, string? O);

public sealed record CatalogApp(
    string Id,
    string Name,
    string Owner,
    string Repository,
    long? RepositoryId,
    IReadOnlyDictionary<string, string> Summary,
    IReadOnlyList<string> Keywords,
    string Category,
    string? AssetFilter,
    InstallType? InstallType,
    string? Executable,
    IReadOnlyList<CatalogSigner> Signers,
    IReadOnlyList<string> SigningCertSha256,
    string? IconSha256)
{
    public string RepositoryPath => $"{Owner}/{Repository}";

    /// <summary>The short description in the given language, then English, else <c>null</c>.</summary>
    public string? SummaryFor(string language)
    {
        if (Summary.TryGetValue(language, out var s))
        {
            return s;
        }
        var dash = language.IndexOf('-', StringComparison.Ordinal);
        if (dash > 0 && Summary.TryGetValue(language[..dash], out s))
        {
            return s;
        }
        return Summary.TryGetValue("en", out s) ? s : null;
    }

    /// <summary>True if the catalog fixes the expected signer (stronger than trust on first use).</summary>
    public bool HasSignerExpectation => Signers.Count > 0 || SigningCertSha256.Count > 0;
}

/// <summary>An accepted, valid catalog.</summary>
public sealed record AppCatalog(
    int SchemaVersion,
    long Serial,
    DateTimeOffset GeneratedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<CatalogApp> Apps,
    string ContentSha256)
{
    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAt;
}

public static class CatalogCategories
{
    public static readonly IReadOnlyList<string> All =
    [
        "communication", "development", "education", "games", "graphics", "internet", "maps", "multimedia",
        "productivity", "reading", "science", "security", "system", "utilities", "other",
    ];

    public static string Normalize(string id) => All.Contains(id) ? id : "other";
}

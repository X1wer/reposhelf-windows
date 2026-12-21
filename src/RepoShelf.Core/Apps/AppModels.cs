// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json.Serialization;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.Security;

namespace RepoShelf.Core.Apps;

/// <summary>What RepoShelf installed, and how to find, update and remove it again.</summary>
public sealed class InstalledInfo
{
    public InstallType Type { get; set; }

    public long ReleaseId { get; set; }

    public string Tag { get; set; } = string.Empty;

    /// <summary>The version shown to the user (from the tag, the package or the installed program).</summary>
    public string Version { get; set; } = string.Empty;

    public string AssetName { get; set; } = string.Empty;

    public string? AssetSha256 { get; set; }

    public DateTimeOffset InstalledAt { get; set; }

    public DateTimeOffset? ReleasePublishedAt { get; set; }

    public SignerIdentity Signer { get; set; } = SignerIdentity.Unsigned;

    // Portable apps
    public string? InstallDir { get; set; }

    public string? MainExecutable { get; set; }

    /// <summary>Relative path → SHA-256 of every file the package installed.</summary>
    public Dictionary<string, string>? Manifest { get; set; }

    public string? StartMenuShortcut { get; set; }

    public string? DesktopShortcut { get; set; }

    // MSI
    public string? MsiProductCode { get; set; }

    public bool PerMachine { get; set; }

    // MSIX
    public string? MsixName { get; set; }

    public string? MsixPublisher { get; set; }

    // Installer programs
    public string? ArpReference { get; set; }
}

public enum WarningLevel
{
    Info,
    Warning,
    Critical,
}

public enum WarningKind
{
    RepositoryReplaced,
    RepositoryMoved,
    OwnerChanged,
    RepositoryMissing,
    RepositoryArchived,
    SignerChanged,
    SignatureBroken,
    SignatureRemoved,
    CatalogSignerMismatch,
    Unsigned,
    NoChecksum,
    ChecksumMismatch,
    Downgrade,
    DamagedPackage,
    InstalledElsewhere,
    UninstalledOutside,
}

public sealed record AppWarning(WarningKind Kind, WarningLevel Level, DateTimeOffset At, string? Detail = null)
{
    /// <summary>Critical warnings stop automatic updates of the app.</summary>
    public bool BlocksAutomaticUpdates => Level == WarningLevel.Critical;
}

/// <summary>Per-app rules; <c>null</c> = use the global setting.</summary>
public sealed class AppRules
{
    public bool? IncludePrereleases { get; set; }

    public bool? AutoUpdate { get; set; }

    public bool? Notify { get; set; }

    /// <summary>The user chose this file pattern (own sources only; same syntax as the catalog's assetFilter).</summary>
    public string? AssetFilter { get; set; }
}

/// <summary>The newest release found by the last check.</summary>
public sealed record LatestRelease(long ReleaseId, string Tag, string? Version, DateTimeOffset? PublishedAt, string AssetName, long AssetSize, bool Prerelease);

/// <summary>An app on the user's list: installed, followed, favorite or added by the user.</summary>
public sealed class TrackedApp
{
    /// <summary>Stable key: the catalog ID, or "gh.owner.repo" for repositories the user added.</summary>
    public string Key { get; set; } = string.Empty;

    public string? CatalogId { get; set; }

    public string Owner { get; set; } = string.Empty;

    public string Repository { get; set; } = string.Empty;

    /// <summary>GitHub's permanent repository ID (pinned at the first contact).</summary>
    public long? RepositoryId { get; set; }

    public string Name { get; set; } = string.Empty;

    public bool IsOwnSource { get; set; }

    public bool Favorite { get; set; }

    /// <summary>Checked for updates (on for installed apps, can be turned off).</summary>
    public bool Monitored { get; set; } = true;

    public InstalledInfo? Installed { get; set; }

    public LatestRelease? Latest { get; set; }

    public DateTimeOffset? LastChecked { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset AddedAt { get; set; }

    public AppRules Rules { get; set; } = new();

    public List<AppWarning> Warnings { get; set; } = [];

    /// <summary>The release the user chose to skip (no reminder for that one).</summary>
    public long? SkippedReleaseId { get; set; }

    [JsonIgnore]
    public string RepositoryPath => $"{Owner}/{Repository}";

    [JsonIgnore]
    public bool IsInstalled => Installed is not null;

    [JsonIgnore]
    public bool HasCriticalWarning => Warnings.Any(w => w.Level == WarningLevel.Critical);

    [JsonIgnore]
    public bool UpdateAvailable => Installed is not null && Latest is not null && UpdateDecision.IsUpdate(Installed, Latest)
        && Latest.ReleaseId != SkippedReleaseId;

    public void SetWarning(WarningKind kind, WarningLevel level, DateTimeOffset at, string? detail = null)
    {
        Warnings.RemoveAll(w => w.Kind == kind);
        Warnings.Add(new AppWarning(kind, level, at, detail));
    }

    public void ClearWarning(WarningKind kind) => Warnings.RemoveAll(w => w.Kind == kind);
}

public static class UpdateDecision
{
    /// <summary>
    /// Is the latest release an update of the installed one? A different release is an update if its version is
    /// higher, or – when either version cannot be read – if it was published later. A lower version is never offered
    /// as an update (no silent downgrade).
    /// </summary>
    public static bool IsUpdate(InstalledInfo installed, LatestRelease latest)
    {
        if (latest.ReleaseId == installed.ReleaseId)
        {
            return false;
        }
        var a = Releases.ReleaseVersion.TryParse(latest.Version ?? latest.Tag);
        var b = Releases.ReleaseVersion.TryParse(installed.Tag) ?? Releases.ReleaseVersion.TryParse(installed.Version);
        if (a is not null && b is not null)
        {
            return a.CompareTo(b) > 0;
        }
        return latest.PublishedAt is DateTimeOffset p && installed.ReleasePublishedAt is DateTimeOffset q && p > q;
    }

    /// <summary>True if installing <paramref name="candidate"/> would go back to an older version.</summary>
    public static bool IsDowngrade(InstalledInfo? installed, string candidateTag)
    {
        if (installed is null)
        {
            return false;
        }
        var a = Releases.ReleaseVersion.TryParse(candidateTag);
        var b = Releases.ReleaseVersion.TryParse(installed.Tag) ?? Releases.ReleaseVersion.TryParse(installed.Version);
        return a is not null && b is not null && a.CompareTo(b) < 0;
    }
}

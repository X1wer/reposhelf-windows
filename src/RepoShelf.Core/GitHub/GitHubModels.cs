// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
namespace RepoShelf.Core.GitHub;

public sealed record GitHubRepository(
    long Id,
    string Owner,
    string Name,
    string FullName,
    string? Description,
    string HtmlUrl,
    string? LicenseSpdx,
    string? LicenseName,
    bool Archived,
    bool Fork,
    string? OwnerAvatarUrl,
    string? OwnerType,
    int Stars,
    DateTimeOffset? PushedAt,
    string? Homepage);

public sealed record GitHubAsset(
    long Id,
    string Name,
    long Size,
    string? Sha256,
    Uri DownloadUrl,
    string? ContentType,
    DateTimeOffset? UpdatedAt);

public sealed record GitHubRelease(
    long Id,
    string TagName,
    string? Name,
    string? Body,
    bool Draft,
    bool Prerelease,
    DateTimeOffset? PublishedAt,
    string HtmlUrl,
    IReadOnlyList<GitHubAsset> Assets)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? TagName : Name!;
}

public sealed record GitHubReadme(string Markdown, string? HtmlUrl, string? DownloadUrl);

public sealed record RateLimitInfo(int? Remaining, int? Limit, DateTimeOffset? ResetAt);

public class GitHubException : Exception
{
    public GitHubException(string message) : base(message)
    {
    }
}

public sealed class GitHubNotFoundException : GitHubException
{
    public GitHubNotFoundException(string what) : base($"Not found: {what}")
    {
    }
}

public sealed class GitHubRateLimitException : GitHubException
{
    public GitHubRateLimitException(DateTimeOffset? resetAt) : base("GitHub request limit reached.") => ResetAt = resetAt;

    public DateTimeOffset? ResetAt { get; }
}

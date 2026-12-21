// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RepoShelf.Core.Net;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.GitHub;

/// <summary>
/// Read-only, anonymous access to the GitHub REST API. Responses are cached with their ETag: a conditional request
/// answered with 304 does not count against the hourly limit (60 requests per hour without sign-in).
/// </summary>
public sealed class GitHubClient
{
    private const long MaxApiBytes = 8 * 1024 * 1024;
    private const long MaxReadmeBytes = 2 * 1024 * 1024;
    private static readonly Uri ApiBase = new("https://api.github.com/");

    private readonly SecureHttp _http;
    private readonly string? _cacheDir;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _rateLock = new();

    public GitHubClient(SecureHttp http, string? cacheDir, Func<DateTimeOffset>? clock = null)
    {
        _http = http;
        _cacheDir = cacheDir;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        if (_cacheDir is not null)
        {
            Directory.CreateDirectory(_cacheDir);
        }
    }

    public RateLimitInfo RateLimit { get; private set; } = new(null, null, null);

    /// <summary>True if the anonymous limit is (nearly) used up; checks should stop until <see cref="RateLimitInfo.ResetAt"/>.</summary>
    public bool IsRateLimited(int reserve = 0)
    {
        lock (_rateLock)
        {
            return RateLimit.Remaining is int r && r <= reserve && RateLimit.ResetAt is DateTimeOffset reset && reset > _clock();
        }
    }

    public async Task<GitHubRepository> GetRepositoryAsync(string owner, string name, CancellationToken ct)
    {
        using var doc = await GetJsonAsync($"repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(name)}", $"repository {owner}/{name}", ct).ConfigureAwait(false);
        return ParseRepository(doc.RootElement);
    }

    /// <summary>The repository by its permanent ID (follows renames and transfers).</summary>
    public async Task<GitHubRepository> GetRepositoryByIdAsync(long id, CancellationToken ct)
    {
        using var doc = await GetJsonAsync($"repositories/{id.ToString(CultureInfo.InvariantCulture)}", $"repository #{id}", ct).ConfigureAwait(false);
        return ParseRepository(doc.RootElement);
    }

    public async Task<IReadOnlyList<GitHubRelease>> GetReleasesAsync(string owner, string name, int perPage, CancellationToken ct)
    {
        using var doc = await GetJsonAsync(
            $"repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(name)}/releases?per_page={Math.Clamp(perPage, 1, 100)}",
            $"releases of {owner}/{name}", ct).ConfigureAwait(false);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new GitHubException("Unexpected answer from GitHub.");
        }
        var list = new List<GitHubRelease>();
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            var release = ParseRelease(r);
            if (release is not null)
            {
                list.Add(release);
            }
        }
        return list;
    }

    public async Task<GitHubReadme?> GetReadmeAsync(string owner, string name, CancellationToken ct)
    {
        try
        {
            using var doc = await GetJsonAsync($"repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(name)}/readme",
                $"README of {owner}/{name}", ct, MaxReadmeBytes * 2).ConfigureAwait(false);
            var root = doc.RootElement;
            var encoding = Str(root, "encoding");
            var content = Str(root, "content");
            if (encoding != "base64" || content is null)
            {
                return null;
            }
            var bytes = Convert.FromBase64String(content.Replace("\n", string.Empty, StringComparison.Ordinal));
            if (bytes.Length > MaxReadmeBytes)
            {
                return null;
            }
            return new GitHubReadme(Encoding.UTF8.GetString(bytes), Str(root, "html_url"), Str(root, "download_url"));
        }
        catch (GitHubNotFoundException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private async Task<JsonDocument> GetJsonAsync(string relative, string what, CancellationToken ct, long maxBytes = MaxApiBytes)
    {
        var uri = new Uri(ApiBase, relative);
        var cacheKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
        var cached = ReadCache(cacheKey);
        if (IsRateLimited() && cached is not null)
        {
            return JsonDocument.Parse(cached.Value.Body);
        }
        if (IsRateLimited())
        {
            throw new GitHubRateLimitException(RateLimit.ResetAt);
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_http.RequestTimeout);
        using var response = await _http.GetAsync(uri, h =>
        {
            h.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            h.Add("X-GitHub-Api-Version", "2022-11-28");
            if (cached?.ETag is string etag)
            {
                h.TryAddWithoutValidation("If-None-Match", etag);
            }
        }, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        UpdateRateLimit(response);
        if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
        {
            return JsonDocument.Parse(cached.Value.Body);
        }
        if (response.StatusCode == HttpStatusCode.NotFound || response.StatusCode == HttpStatusCode.Gone)
        {
            throw new GitHubNotFoundException(what);
        }
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            if (RateLimit.Remaining == 0 || response.Headers.RetryAfter is not null)
            {
                if (cached is not null)
                {
                    return JsonDocument.Parse(cached.Value.Body);
                }
                throw new GitHubRateLimitException(RateLimit.ResetAt ?? _clock().AddMinutes(1));
            }
            throw new GitHubException($"GitHub refused the request (HTTP {(int)response.StatusCode}).");
        }
        if (response.StatusCode == HttpStatusCode.UnavailableForLegalReasons)
        {
            throw new GitHubNotFoundException(what);
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new GitHubException($"GitHub error (HTTP {(int)response.StatusCode}).");
        }
        var body = await SecureHttp.ReadLimitedAsync(response.Content, maxBytes, cts.Token).ConfigureAwait(false);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            throw new GitHubException("Unexpected answer from GitHub.");
        }
        var newEtag = response.Headers.ETag?.ToString();
        if (newEtag is not null)
        {
            WriteCache(cacheKey, newEtag, body);
        }
        return doc;
    }

    private void UpdateRateLimit(HttpResponseMessage response)
    {
        int? remaining = HeaderInt(response, "x-ratelimit-remaining");
        int? limit = HeaderInt(response, "x-ratelimit-limit");
        var reset = HeaderInt(response, "x-ratelimit-reset") is int r ? DateTimeOffset.FromUnixTimeSeconds(r) : (DateTimeOffset?)null;
        if (remaining is null && reset is null)
        {
            return;
        }
        lock (_rateLock)
        {
            RateLimit = new RateLimitInfo(remaining, limit, reset);
        }
    }

    private static int? HeaderInt(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values)
        && int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private (string? ETag, byte[] Body)? ReadCache(string key)
    {
        if (_cacheDir is null)
        {
            return null;
        }
        try
        {
            var meta = Path.Combine(_cacheDir, key + ".etag");
            var data = Path.Combine(_cacheDir, key + ".json");
            if (!File.Exists(meta) || !File.Exists(data))
            {
                return null;
            }
            return (File.ReadAllText(meta), File.ReadAllBytes(data));
        }
        catch (IOException)
        {
            return null;
        }
    }

    private void WriteCache(string key, string etag, byte[] body)
    {
        if (_cacheDir is null)
        {
            return;
        }
        try
        {
            AtomicFile.WriteAllBytes(Path.Combine(_cacheDir, key + ".json"), body);
            AtomicFile.WriteAllBytes(Path.Combine(_cacheDir, key + ".etag"), Encoding.ASCII.GetBytes(etag));
        }
        catch (IOException)
        {
        }
    }

    internal static GitHubRepository ParseRepository(JsonElement r)
    {
        var owner = r.TryGetProperty("owner", out var o) && o.ValueKind == JsonValueKind.Object ? o : default;
        var license = r.TryGetProperty("license", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
        var fullName = Str(r, "full_name") ?? throw new GitHubException("Unexpected answer from GitHub.");
        var slash = fullName.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0)
        {
            throw new GitHubException("Unexpected answer from GitHub.");
        }
        var spdx = license.ValueKind == JsonValueKind.Object ? Str(license, "spdx_id") : null;
        return new GitHubRepository(
            Id: r.GetProperty("id").GetInt64(),
            Owner: fullName[..slash],
            Name: fullName[(slash + 1)..],
            FullName: fullName,
            Description: TextSafety.Sanitize(Str(r, "description"), 500),
            HtmlUrl: Str(r, "html_url") ?? $"https://github.com/{fullName}",
            LicenseSpdx: spdx is "NOASSERTION" ? null : spdx,
            LicenseName: license.ValueKind == JsonValueKind.Object ? TextSafety.Sanitize(Str(license, "name"), 200) : null,
            Archived: Bool(r, "archived"),
            Fork: Bool(r, "fork"),
            OwnerAvatarUrl: owner.ValueKind == JsonValueKind.Object ? Str(owner, "avatar_url") : null,
            OwnerType: owner.ValueKind == JsonValueKind.Object ? Str(owner, "type") : null,
            Stars: r.TryGetProperty("stargazers_count", out var s) && s.TryGetInt32(out var si) ? si : 0,
            PushedAt: Time(r, "pushed_at"),
            Homepage: Str(r, "homepage"));
    }

    internal static GitHubRelease? ParseRelease(JsonElement r)
    {
        if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out var id))
        {
            return null;
        }
        var tag = Str(r, "tag_name");
        if (string.IsNullOrEmpty(tag))
        {
            return null;
        }
        var assets = new List<GitHubAsset>();
        if (r.TryGetProperty("assets", out var a) && a.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in a.EnumerateArray())
            {
                var parsed = ParseAsset(asset);
                if (parsed is not null)
                {
                    assets.Add(parsed);
                }
            }
        }
        return new GitHubRelease(id, TextSafety.Sanitize(tag, 200), TextSafety.Sanitize(Str(r, "name"), 300), TextSafety.Sanitize(Str(r, "body"), 100_000),
            Bool(r, "draft"), Bool(r, "prerelease"), Time(r, "published_at") ?? Time(r, "created_at"),
            Str(r, "html_url") ?? string.Empty, assets);
    }

    private static GitHubAsset? ParseAsset(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out var id)
            || !a.TryGetProperty("size", out var sizeEl) || !sizeEl.TryGetInt64(out var size) || size < 0)
        {
            return null;
        }
        var name = Str(a, "name");
        var url = Str(a, "browser_download_url");
        if (string.IsNullOrEmpty(name) || url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !SecureHttp.IsAllowed(uri))
        {
            return null;
        }
        if (Str(a, "state") is string state && state != "uploaded")
        {
            return null;
        }
        string? sha = null;
        if (Str(a, "digest") is string digest && digest.StartsWith("sha256:", StringComparison.Ordinal))
        {
            var hex = digest["sha256:".Length..].ToLowerInvariant();
            sha = Hashing.IsSha256Hex(hex) ? hex : null;
        }
        return new GitHubAsset(id, name, size, sha, uri, Str(a, "content_type"), Time(a, "updated_at"));
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static DateTimeOffset? Time(JsonElement e, string name) =>
        Str(e, name) is string s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
}

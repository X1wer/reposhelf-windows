// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using RepoShelf.Core.Net;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.Catalog;

/// <summary>
/// App icons for the home page. A catalog icon is shown only if its SHA-256 matches the signed catalog, so the
/// signature covers the image too. Order: built into the app → cache → download next to the catalog.
/// </summary>
public sealed class IconService
{
    public const int MaxIconBytes = 64 * 1024;
    public const int MaxAvatarBytes = 256 * 1024;
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly SecureHttp _http;
    private readonly string _cacheDir;
    private readonly ConcurrentDictionary<string, Task<byte[]?>> _inFlight = new();

    public IconService(SecureHttp http, string cacheDir)
    {
        _http = http;
        _cacheDir = cacheDir;
        Directory.CreateDirectory(cacheDir);
    }

    public Task<byte[]?> CatalogIconAsync(string catalogId, string sha256, Uri url, CancellationToken ct) =>
        _inFlight.GetOrAdd("c:" + sha256, _ => LoadCatalogIconAsync(catalogId, sha256, url, ct));

    private async Task<byte[]?> LoadCatalogIconAsync(string catalogId, string sha256, Uri url, CancellationToken ct)
    {
        var bundled = EmbeddedResources.ReadBytes($"catalog/icons/{catalogId}.png");
        if (bundled is not null && Hashing.Sha256Hex(bundled) == sha256)
        {
            return bundled;
        }
        var cached = Path.Combine(_cacheDir, sha256 + ".png");
        try
        {
            if (File.Exists(cached))
            {
                var bytes = await File.ReadAllBytesAsync(cached, ct).ConfigureAwait(false);
                if (Hashing.Sha256Hex(bytes) == sha256)
                {
                    return bytes;
                }
            }
            var downloaded = await _http.GetBytesAsync(url, MaxIconBytes, null, ct).ConfigureAwait(false);
            if (Hashing.Sha256Hex(downloaded) != sha256 || !IsPng(downloaded))
            {
                return null;
            }
            AtomicFile.WriteAllBytes(cached, downloaded);
            return downloaded;
        }
        catch (Exception e) when (e is HttpFailureException or HttpRequestException or IOException or TaskCanceledException)
        {
            return null;
        }
    }

    /// <summary>The repository owner's avatar (for repositories the user added), cached.</summary>
    public Task<byte[]?> AvatarAsync(Uri url, CancellationToken ct) =>
        _inFlight.GetOrAdd("a:" + url.AbsoluteUri, _ => LoadAvatarAsync(url, ct));

    private async Task<byte[]?> LoadAvatarAsync(Uri url, CancellationToken ct)
    {
        if (!SecureHttp.IsAllowed(url))
        {
            return null;
        }
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url.AbsoluteUri)));
        var cached = Path.Combine(_cacheDir, "avatar-" + key);
        try
        {
            if (File.Exists(cached) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cached) < TimeSpan.FromDays(14))
            {
                return await File.ReadAllBytesAsync(cached, ct).ConfigureAwait(false);
            }
            var sized = new UriBuilder(url) { Query = "s=128" }.Uri;
            var bytes = await _http.GetBytesAsync(sized, MaxAvatarBytes, null, ct).ConfigureAwait(false);
            AtomicFile.WriteAllBytes(cached, bytes);
            return bytes;
        }
        catch (Exception e) when (e is HttpFailureException or HttpRequestException or IOException or TaskCanceledException)
        {
            return null;
        }
    }

    public static bool IsPng(byte[] data) => data.Length > 24 && data.AsSpan(0, 8).SequenceEqual(PngSignature);
}

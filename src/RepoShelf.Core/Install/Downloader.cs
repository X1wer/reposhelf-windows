// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using RepoShelf.Core.GitHub;
using RepoShelf.Core.Net;

namespace RepoShelf.Core.Install;

public sealed record DownloadProgress(long Received, long Total);

public sealed class DownloadException : Exception
{
    public DownloadException(string message) : base(message)
    {
    }
}

/// <summary>Resumable download of a release file into RepoShelf's own download folder.</summary>
public sealed partial class Downloader
{
    /// <summary>The largest release file RepoShelf downloads.</summary>
    public const long MaxFileBytes = 8L * 1024 * 1024 * 1024;

    /// <summary>Total size of unfinished downloads kept for resuming.</summary>
    public const long MaxPartialBytes = 2L * 1024 * 1024 * 1024;

    private readonly SecureHttp _http;
    private readonly string _dir;

    public Downloader(SecureHttp http, string downloadDir)
    {
        _http = http;
        _dir = downloadDir;
    }

    [GeneratedRegex(@"[^A-Za-z0-9._-]")]
    private static partial Regex UnsafeChars();

    /// <summary>Downloads the asset; returns the path of the complete file and its SHA-256.</summary>
    public async Task<(string Path, string Sha256)> DownloadAsync(GitHubAsset asset, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (asset.Size <= 0 || asset.Size > MaxFileBytes)
        {
            throw new DownloadException("The file is too large.");
        }
        Directory.CreateDirectory(_dir);
        TrimPartials();
        var safeName = UnsafeChars().Replace(asset.Name, "_");
        if (safeName.Length > 120)
        {
            safeName = safeName[^120..];
        }
        var final = Path.Combine(_dir, $"{asset.Id}-{safeName}");
        var part = final + ".part";
        if (File.Exists(final))
        {
            File.Delete(final); // never reuse an earlier, unverified file
        }
        long existing = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (existing > asset.Size)
        {
            File.Delete(part);
            existing = 0;
        }
        if (existing < asset.Size)
        {
            using var response = await _http.GetAsync(asset.DownloadUrl, h =>
            {
                h.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
                if (existing > 0)
                {
                    h.Range = new RangeHeaderValue(existing, null);
                }
            }, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent
                && response.Content.Headers.ContentRange?.From == existing;
            if (!response.IsSuccessStatusCode)
            {
                throw new DownloadException($"Download failed (HTTP {(int)response.StatusCode}).");
            }
            if (!append)
            {
                existing = 0;
            }
            var remaining = asset.Size - existing;
            if (response.Content.Headers.ContentLength is long len && len != remaining)
            {
                throw new DownloadException("The server sent a file of unexpected size.");
            }
            await using (var output = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            {
                var buffer = new byte[1 << 16];
                var received = existing;
                var lastReport = Environment.TickCount64;
                progress?.Report(new DownloadProgress(received, asset.Size));
                while (true)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    idle.CancelAfter(TimeSpan.FromSeconds(60)); // stalled connection
                    int read;
                    try
                    {
                        read = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new DownloadException("The download stalled.");
                    }
                    if (read == 0)
                    {
                        break;
                    }
                    received += read;
                    if (received > asset.Size)
                    {
                        throw new DownloadException("The server sent more data than expected.");
                    }
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    if (Environment.TickCount64 - lastReport > 150)
                    {
                        progress?.Report(new DownloadProgress(received, asset.Size));
                        lastReport = Environment.TickCount64;
                    }
                }
                progress?.Report(new DownloadProgress(received, asset.Size));
            }
        }
        if (new FileInfo(part).Length != asset.Size)
        {
            throw new DownloadException("The download is incomplete.");
        }
        File.Move(part, final, overwrite: true);
        string sha;
        await using (var fs = new FileStream(final, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan | FileOptions.Asynchronous))
        {
            sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false));
        }
        return (final, sha);
    }

    /// <summary>Deletes the oldest unfinished downloads above the limit.</summary>
    private void TrimPartials()
    {
        try
        {
            var parts = new DirectoryInfo(_dir).GetFiles("*.part").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            long total = 0;
            foreach (var f in parts)
            {
                total += f.Length;
                if (total > MaxPartialBytes || DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromDays(7))
                {
                    f.Delete();
                }
            }
        }
        catch (IOException)
        {
        }
    }

    public void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path) && Path.GetFullPath(path).StartsWith(Path.GetFullPath(_dir), StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(path);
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

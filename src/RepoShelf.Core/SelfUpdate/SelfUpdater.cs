// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.GitHub;
using RepoShelf.Core.Install;
using RepoShelf.Core.Net;
using RepoShelf.Core.Releases;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.SelfUpdate;

public sealed record ReleaseManifestFile(string Name, string Arch, long Size, string Sha256);

/// <summary>
/// <c>release.json</c> of a RepoShelf Windows release, signed with the release key (<c>release.json.sig</c>). The
/// self-update trusts only this signature – not the repository, not the file name – so a compromised GitHub account
/// alone cannot push a malicious update.
/// </summary>
public sealed record ReleaseManifest(string Version, string Tag, IReadOnlyList<ReleaseManifestFile> Files)
{
    public const string Product = "reposhelf-windows";

    public static ReleaseManifest? Parse(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var r = doc.RootElement;
            if (r.GetProperty("format").GetInt32() != 1 || r.GetProperty("product").GetString() != Product)
            {
                return null;
            }
            var version = r.GetProperty("version").GetString();
            var tag = r.GetProperty("tag").GetString();
            if (version is null || tag is null || ReleaseVersion.TryParse(version) is null)
            {
                return null;
            }
            var files = new List<ReleaseManifestFile>();
            foreach (var f in r.GetProperty("files").EnumerateArray().Take(16))
            {
                var name = f.GetProperty("name").GetString();
                var arch = f.GetProperty("arch").GetString();
                var size = f.GetProperty("size").GetInt64();
                var sha = f.GetProperty("sha256").GetString();
                if (name is null || arch is null || size <= 0 || !Hashing.IsSha256Hex(sha) || PortablePackage.NormalizeEntryName(name) != name)
                {
                    return null;
                }
                files.Add(new ReleaseManifestFile(name, arch, size, sha!));
            }
            return new ReleaseManifest(version, tag, files);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}

public sealed record SelfUpdateOffer(ReleaseManifest Manifest, ReleaseManifestFile File, GitHubAsset Asset, GitHubRelease Release);

/// <summary>Updates RepoShelf Windows itself from its own GitHub repository (only the installed copy).</summary>
public sealed class SelfUpdater
{
    public const string Owner = "X1wer";
    public const string Repository = "reposhelf-windows";

    private readonly GitHubClient _github;
    private readonly SecureHttp _http;
    private readonly IReadOnlyList<TrustedKey> _keys;

    public SelfUpdater(GitHubClient github, SecureHttp http, IReadOnlyList<TrustedKey>? keys = null)
    {
        _github = github;
        _http = http;
        _keys = keys ?? BuiltInKeys.ReleaseKeys;
    }

    public static ReleaseVersion CurrentVersion
    {
        get
        {
            var v = typeof(SelfUpdater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
            return ReleaseVersion.TryParse(v.Split('+')[0]) ?? new ReleaseVersion([0, 0, 0], null);
        }
    }

    public static string ArchName => AssetClassifier.MachineArch switch
    {
        CpuArch.Arm64 => "arm64",
        CpuArch.X86 => "x86",
        _ => "x64",
    };

    /// <summary>A newer, correctly signed release, or <c>null</c>.</summary>
    public async Task<SelfUpdateOffer?> CheckAsync(CancellationToken ct)
    {
        var releases = await _github.GetReleasesAsync(Owner, Repository, 5, ct).ConfigureAwait(false);
        foreach (var release in releases.Where(r => !r.Draft && !r.Prerelease).OrderByDescending(r => r.PublishedAt))
        {
            var json = release.Assets.FirstOrDefault(a => a.Name == "release.json");
            var sig = release.Assets.FirstOrDefault(a => a.Name == "release.json.sig");
            if (json is null || sig is null)
            {
                continue;
            }
            var jsonBytes = await _http.GetBytesAsync(json.DownloadUrl, 64 * 1024, null, ct).ConfigureAwait(false);
            var sigBytes = await _http.GetBytesAsync(sig.DownloadUrl, DetachedSignature.MaxBytes, null, ct).ConfigureAwait(false);
            if (DetachedSignature.Verify(jsonBytes, sigBytes, _keys) is null)
            {
                continue; // unsigned or wrongly signed: never offered
            }
            var manifest = ReleaseManifest.Parse(jsonBytes);
            if (manifest is null || ReleaseVersion.TryParse(manifest.Version)!.CompareTo(CurrentVersion) <= 0)
            {
                return null;
            }
            var file = manifest.Files.FirstOrDefault(f => f.Arch == ArchName) ?? manifest.Files.FirstOrDefault(f => f.Arch == "x64" && ArchName == "arm64");
            var asset = file is null ? null : release.Assets.FirstOrDefault(a => a.Name == file.Name && a.Size == file.Size);
            return file is null || asset is null ? null : new SelfUpdateOffer(manifest, file, asset, release);
        }
        return null;
    }

    /// <summary>
    /// Downloads and verifies the new program file, then swaps it in (a running program file can be renamed, not
    /// overwritten) and starts it. The caller exits after this returns <c>true</c>.
    /// </summary>
    public async Task<bool> ApplyAsync(SelfUpdateOffer offer, string downloadDir, IProgress<DownloadProgress>? progress, bool startNew, CancellationToken ct)
    {
        var current = Environment.ProcessPath ?? throw new InvalidOperationException("unknown program path");
        if (!string.Equals(Path.GetFullPath(current), Path.GetFullPath(AppPaths.SelfInstallExe), StringComparison.OrdinalIgnoreCase))
        {
            return false; // only the installed copy updates itself
        }
        var downloader = new Downloader(_http, downloadDir);
        var (path, sha) = await downloader.DownloadAsync(offer.Asset, progress, ct).ConfigureAwait(false);
        try
        {
            if (!Hashing.HexEquals(sha, offer.File.Sha256) || new FileInfo(path).Length != offer.File.Size)
            {
                return false;
            }
            var dir = Path.GetDirectoryName(current)!;
            var next = Path.Combine(dir, "RepoShelf.new.exe");
            var old = Path.Combine(dir, "RepoShelf.old.exe");
            File.Copy(path, next, overwrite: true);
            if (!Hashing.HexEquals(Hashing.Sha256HexOfFile(next), offer.File.Sha256))
            {
                File.Delete(next);
                return false;
            }
            if (File.Exists(old))
            {
                File.Delete(old);
            }
            File.Move(current, old);
            try
            {
                File.Move(next, current);
            }
            catch (IOException)
            {
                File.Move(old, current); // undo
                throw;
            }
            if (startNew)
            {
                using var _ = Process.Start(new ProcessStartInfo { FileName = current, Arguments = "--after-self-update", UseShellExecute = false });
            }
            return true;
        }
        finally
        {
            downloader.DeleteQuietly(path);
        }
    }

    /// <summary>Removes the previous program file after a self-update (called at startup).</summary>
    public static void CleanUpOldVersion()
    {
        var current = Environment.ProcessPath;
        if (current is null)
        {
            return;
        }
        var old = Path.Combine(Path.GetDirectoryName(current)!, "RepoShelf.old.exe");
        for (var i = 0; i < 10 && File.Exists(old); i++)
        {
            try
            {
                File.Delete(old);
            }
            catch (IOException)
            {
                Thread.Sleep(300);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(300);
            }
        }
    }
}

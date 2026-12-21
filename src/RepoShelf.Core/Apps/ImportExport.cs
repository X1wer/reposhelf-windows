// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.Install;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.Apps;

/// <summary>
/// Export and import of the app list. The file contains no secrets and no trust data (signers, checksums); importing
/// only adds apps to the list as followed – it never installs anything.
/// </summary>
public static class ImportExport
{
    public const string Format = "reposhelf-windows-apps";
    public const int MaxBytes = 1024 * 1024;
    public const int MaxApps = 1000;

    public sealed record ExportedApp(string? CatalogId, string Owner, string Repository, long? RepositoryId, string Name, bool Favorite, bool Monitored, bool OwnSource, bool? IncludePrereleases, string? AssetFilter);

    private sealed record ExportFile(string Format, int Version, DateTimeOffset ExportedAt, List<ExportedApp> Apps);

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static byte[] Export(IEnumerable<TrackedApp> apps) => JsonSerializer.SerializeToUtf8Bytes(new ExportFile(Format, 1, DateTimeOffset.UtcNow,
        apps.Select(a => new ExportedApp(a.CatalogId, a.Owner, a.Repository, a.RepositoryId, a.Name, a.Favorite, a.Monitored, a.IsOwnSource,
            a.Rules.IncludePrereleases, a.Rules.AssetFilter)).ToList()), Options);

    public sealed record ImportResult(int Added, int AlreadyPresent, int Invalid);

    public static ImportResult Import(byte[] bytes, AppStore store, AppCatalog? catalog)
    {
        if (bytes.Length > MaxBytes)
        {
            throw new InvalidDataException("The file is too large.");
        }
        ExportFile? file;
        try
        {
            file = JsonSerializer.Deserialize<ExportFile>(bytes, Options);
        }
        catch (JsonException)
        {
            throw new InvalidDataException("This is not a RepoShelf Windows app list.");
        }
        if (file is null || file.Format != Format || file.Version != 1 || file.Apps is null)
        {
            throw new InvalidDataException("This is not a RepoShelf Windows app list.");
        }
        int added = 0, present = 0, invalid = 0;
        foreach (var e in file.Apps.Take(MaxApps))
        {
            var (owner, repo) = CatalogParser.SplitRepository($"{e.Owner}/{e.Repository}");
            var entry = e.CatalogId is null ? null : catalog?.Apps.FirstOrDefault(a => a.Id == e.CatalogId);
            if (owner is null || repo is null || (e.CatalogId is not null && entry is null) || e.Name is null
                || e.Name.Length is < 1 or > 100 || !TextSafety.IsDisplaySafe(e.Name)
                || (e.AssetFilter is not null && AssetFilterSyntax.CompileOrNull(e.AssetFilter) is null))
            {
                invalid++;
                continue;
            }
            var key = entry?.Id ?? InstallCoordinator.OwnSourceKey(owner, repo);
            if (store.Get(key) is not null || store.FindByRepository(owner, repo, entry?.RepositoryId ?? e.RepositoryId) is not null)
            {
                present++;
                continue;
            }
            store.Update(key, _ => new TrackedApp
            {
                Key = key,
                CatalogId = entry?.Id,
                Owner = entry?.Owner ?? owner,
                Repository = entry?.Repository ?? repo,
                // The catalog's ID is authoritative; an ID from a file is only a hint and is re-checked on first contact.
                RepositoryId = entry?.RepositoryId,
                Name = entry?.Name ?? e.Name,
                Favorite = e.Favorite,
                Monitored = e.Monitored,
                IsOwnSource = entry is null,
                AddedAt = DateTimeOffset.UtcNow,
                Rules = new AppRules { IncludePrereleases = e.IncludePrereleases, AssetFilter = entry is null ? e.AssetFilter : null },
            });
            added++;
        }
        return new ImportResult(added, present, invalid + Math.Max(0, file.Apps.Count - MaxApps));
    }
}

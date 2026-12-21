// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.Catalog;

public enum CatalogInvalidReason
{
    TooLarge,
    MalformedJson,
    UnsupportedSchemaVersion,
    WrongPlatform,
    BadHeader,
    Empty,
    TooManyInvalidEntries,
}

public abstract record CatalogParseResult
{
    public sealed record Parsed(AppCatalog Catalog, IReadOnlyList<string> Rejected) : CatalogParseResult;

    public sealed record Invalid(CatalogInvalidReason Reason, string? Detail = null) : CatalogParseResult;
}

/// <summary>
/// Parses the built catalog (docs/SCHEMA.md in the catalog repository). The bytes must already have passed the
/// signature check. Invalid entries are skipped one by one; if more than 20% are invalid, the whole catalog is rejected.
/// </summary>
public static partial class CatalogParser
{
    public const int SupportedSchemaVersion = 1;
    public const int MaxBytes = 8 * 1024 * 1024;
    public const int MaxApps = 20_000;
    public const long MaxSerial = 1L << 40;
    public const int MaxValidityDays = 366;

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{1,63}$")]
    private static partial Regex IdRegex();

    [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$")]
    private static partial Regex OwnerRegex();

    [GeneratedRegex("^[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex RepoNameRegex();

    [GeneratedRegex("^[a-z]{2}(?:-[A-Z]{2})?$")]
    private static partial Regex LanguageRegex();

    [GeneratedRegex("^[^<>:\"/\\\\|?*\\x00-\\x1f]+$")]
    private static partial Regex PathSegmentRegex();

    private static readonly HashSet<string> ReservedNames = new(StringComparer.Ordinal)
    {
        "con", "prn", "aux", "nul",
        "com0", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt0", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    public static CatalogParseResult Parse(byte[] bytes)
    {
        if (bytes.Length > MaxBytes)
        {
            return new CatalogParseResult.Invalid(CatalogInvalidReason.TooLarge);
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16, CommentHandling = JsonCommentHandling.Disallow });
        }
        catch (JsonException e)
        {
            return new CatalogParseResult.Invalid(CatalogInvalidReason.MalformedJson, e.Message);
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || HasDuplicateKeys(root))
            {
                return new CatalogParseResult.Invalid(CatalogInvalidReason.MalformedJson);
            }
            if (!root.TryGetProperty("schemaVersion", out var sv) || sv.ValueKind != JsonValueKind.Number || !sv.TryGetInt32(out var schemaVersion))
            {
                return new CatalogParseResult.Invalid(CatalogInvalidReason.BadHeader, "schemaVersion");
            }
            if (schemaVersion != SupportedSchemaVersion)
            {
                return new CatalogParseResult.Invalid(CatalogInvalidReason.UnsupportedSchemaVersion, schemaVersion.ToString(CultureInfo.InvariantCulture));
            }
            if (!root.TryGetProperty("platform", out var platform) || platform.ValueKind != JsonValueKind.String || platform.GetString() != "windows")
            {
                return new CatalogParseResult.Invalid(CatalogInvalidReason.WrongPlatform);
            }
            if (!root.TryGetProperty("catalogSerial", out var serialEl) || serialEl.ValueKind != JsonValueKind.Number
                || !serialEl.TryGetInt64(out var serial) || serial < 1 || serial > MaxSerial)
            {
                return new CatalogParseResult.Invalid(CatalogInvalidReason.BadHeader, "catalogSerial");
            }
            var generatedAt = ParseTime(root, "generatedAt");
            var expiresAt = ParseTime(root, "expiresAt");
            if (generatedAt is null || expiresAt is null || expiresAt <= generatedAt
                || expiresAt.Value - generatedAt.Value > TimeSpan.FromDays(MaxValidityDays))
            {
                return new CatalogParseResult.Invalid(CatalogInvalidReason.BadHeader, "generatedAt/expiresAt");
            }
            if (!root.TryGetProperty("apps", out var appsEl) || appsEl.ValueKind != JsonValueKind.Array)
            {
                return new CatalogParseResult.Invalid(CatalogInvalidReason.BadHeader, "apps");
            }
            var count = appsEl.GetArrayLength();
            if (count == 0)
            {
                return new CatalogParseResult.Invalid(CatalogInvalidReason.Empty);
            }
            if (count > MaxApps)
            {
                return new CatalogParseResult.Invalid(CatalogInvalidReason.TooLarge, "apps");
            }

            var apps = new List<CatalogApp>();
            var rejected = new List<string>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var repos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var counted = 0;
            var index = 0;
            foreach (var entry in appsEl.EnumerateArray())
            {
                index++;
                if (IsUnknownProvider(entry))
                {
                    continue; // forward compatibility: skipped, not counted
                }
                counted++;
                var (app, error) = ParseEntry(entry);
                if (app is not null && !ids.Add(app.Id))
                {
                    (app, error) = (null, "duplicate id");
                }
                if (app is not null && !repos.Add(app.RepositoryPath))
                {
                    ids.Remove(app.Id);
                    (app, error) = (null, "duplicate repository");
                }
                if (app is null)
                {
                    rejected.Add($"#{index}: {error}");
                }
                else
                {
                    apps.Add(app);
                }
            }
            if (counted == 0 || apps.Count == 0)
            {
                return new CatalogParseResult.Invalid(CatalogInvalidReason.Empty);
            }
            if (rejected.Count * 5 > counted)
            {
                return new CatalogParseResult.Invalid(CatalogInvalidReason.TooManyInvalidEntries, string.Join("; ", rejected.Take(5)));
            }
            var catalog = new AppCatalog(schemaVersion, serial, generatedAt.Value, expiresAt.Value,
                apps.OrderBy(a => a.Id, StringComparer.Ordinal).ToList(), Hashing.Sha256Hex(bytes));
            return new CatalogParseResult.Parsed(catalog, rejected);
        }
    }

    private static DateTimeOffset? ParseTime(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        return DateTimeOffset.TryParseExact(el.GetString(), "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : null;
    }

    private static bool IsUnknownProvider(JsonElement entry) =>
        entry.ValueKind == JsonValueKind.Object
        && entry.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object
        && source.TryGetProperty("provider", out var p) && p.ValueKind == JsonValueKind.String
        && p.GetString() != "github";

    internal static (CatalogApp? App, string? Error) ParseEntry(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || HasDuplicateKeys(e))
        {
            return (null, "not an object");
        }
        var id = GetString(e, "id");
        if (id is null || !IdRegex().IsMatch(id) || id.EndsWith('.') || ReservedNames.Contains(id.Split('.')[0]))
        {
            return (null, "invalid id");
        }
        var name = GetString(e, "name");
        if (name is null || name.Length is < 1 or > 100 || !TextSafety.IsDisplaySafe(name))
        {
            return (null, $"{id}: invalid name");
        }
        if (!e.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object)
        {
            return (null, $"{id}: missing source");
        }
        var repository = GetString(source, "repository");
        var (owner, repo) = SplitRepository(repository);
        if (owner is null || repo is null)
        {
            return (null, $"{id}: invalid repository");
        }
        long? repositoryId = null;
        if (source.TryGetProperty("repositoryId", out var rid))
        {
            if (rid.ValueKind != JsonValueKind.Number || !rid.TryGetInt64(out var ridValue) || ridValue < 1 || ridValue > (1L << 53))
            {
                return (null, $"{id}: invalid repositoryId");
            }
            repositoryId = ridValue;
        }
        var category = GetString(e, "category");
        if (category is null)
        {
            return (null, $"{id}: missing category");
        }

        var summary = new Dictionary<string, string>(StringComparer.Ordinal);
        if (e.TryGetProperty("summary", out var sumEl))
        {
            if (sumEl.ValueKind != JsonValueKind.Object || HasDuplicateKeys(sumEl))
            {
                return (null, $"{id}: invalid summary");
            }
            foreach (var p in sumEl.EnumerateObject())
            {
                var text = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
                if (!LanguageRegex().IsMatch(p.Name) || text is null || text.Length is < 1 or > 200 || !TextSafety.IsDisplaySafe(text))
                {
                    return (null, $"{id}: invalid summary");
                }
                summary[p.Name] = text;
            }
            if (summary.Count is < 1 or > 10)
            {
                return (null, $"{id}: invalid summary");
            }
        }

        var keywords = new List<string>();
        if (e.TryGetProperty("keywords", out var kwEl))
        {
            if (kwEl.ValueKind != JsonValueKind.Array || kwEl.GetArrayLength() > 30)
            {
                return (null, $"{id}: invalid keywords");
            }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in kwEl.EnumerateArray())
            {
                var text = k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                if (text is null || text.Length is < 1 or > 40 || !TextSafety.IsDisplaySafe(text) || !seen.Add(text))
                {
                    return (null, $"{id}: invalid keywords");
                }
                keywords.Add(text);
            }
        }

        string? assetFilter = null;
        if (e.TryGetProperty("assetFilter", out var afEl))
        {
            assetFilter = afEl.ValueKind == JsonValueKind.String ? afEl.GetString() : null;
            if (assetFilter is null || AssetFilterSyntax.CompileOrNull(assetFilter) is null)
            {
                return (null, $"{id}: invalid assetFilter");
            }
        }

        InstallType? installType = null;
        if (e.TryGetProperty("installType", out var itEl))
        {
            installType = (itEl.ValueKind == JsonValueKind.String ? itEl.GetString() : null) switch
            {
                "portable" => Catalog.InstallType.Portable,
                "msix" => Catalog.InstallType.Msix,
                "msi" => Catalog.InstallType.Msi,
                "exe" => Catalog.InstallType.Exe,
                _ => null,
            };
            if (installType is null)
            {
                return (null, $"{id}: invalid installType");
            }
        }

        string? executable = null;
        if (e.TryGetProperty("executable", out var exEl))
        {
            executable = exEl.ValueKind == JsonValueKind.String ? exEl.GetString() : null;
            if (executable is null || !IsValidExecutablePath(executable)
                || (installType is not null && installType != Catalog.InstallType.Portable))
            {
                return (null, $"{id}: invalid executable");
            }
        }

        var signers = new List<CatalogSigner>();
        if (e.TryGetProperty("signers", out var sgEl))
        {
            if (sgEl.ValueKind != JsonValueKind.Array || sgEl.GetArrayLength() is < 1 or > 10)
            {
                return (null, $"{id}: invalid signers");
            }
            foreach (var s in sgEl.EnumerateArray())
            {
                if (s.ValueKind != JsonValueKind.Object || HasDuplicateKeys(s))
                {
                    return (null, $"{id}: invalid signers");
                }
                var cn = GetString(s, "cn");
                string? o = null;
                if (s.TryGetProperty("o", out var oEl))
                {
                    o = oEl.ValueKind == JsonValueKind.String ? oEl.GetString() : null;
                    if (o is null || o.Length is < 1 or > 200 || !TextSafety.IsDisplaySafe(o))
                    {
                        return (null, $"{id}: invalid signers");
                    }
                }
                if (cn is null || cn.Length is < 1 or > 200 || !TextSafety.IsDisplaySafe(cn))
                {
                    return (null, $"{id}: invalid signers");
                }
                var signer = new CatalogSigner(cn, o);
                if (signers.Contains(signer))
                {
                    return (null, $"{id}: invalid signers");
                }
                signers.Add(signer);
            }
        }

        var certs = new List<string>();
        if (e.TryGetProperty("signingCertSha256", out var certEl))
        {
            if (certEl.ValueKind != JsonValueKind.Array || certEl.GetArrayLength() is < 1 or > 10)
            {
                return (null, $"{id}: invalid signingCertSha256");
            }
            foreach (var c in certEl.EnumerateArray())
            {
                var hex = c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                if (!Hashing.IsSha256Hex(hex) || certs.Contains(hex!))
                {
                    return (null, $"{id}: invalid signingCertSha256");
                }
                certs.Add(hex!);
            }
        }

        // The icon is not essential: an invalid digest only drops the icon, not the entry.
        string? icon = null;
        if (e.TryGetProperty("iconSha256", out var iconEl) && iconEl.ValueKind == JsonValueKind.String && Hashing.IsSha256Hex(iconEl.GetString()))
        {
            icon = iconEl.GetString();
        }

        return (new CatalogApp(id, name, owner, repo, repositoryId, summary, keywords, CatalogCategories.Normalize(category),
            assetFilter, installType, executable, signers, certs, icon), null);
    }

    /// <summary>Splits <c>owner/name</c> following GitHub's naming rules; nulls when invalid.</summary>
    public static (string? Owner, string? Name) SplitRepository(string? repository)
    {
        if (repository is null)
        {
            return (null, null);
        }
        var parts = repository.Split('/');
        if (parts.Length != 2)
        {
            return (null, null);
        }
        var (owner, name) = (parts[0], parts[1]);
        if (!OwnerRegex().IsMatch(owner) || owner.Contains("--", StringComparison.Ordinal) || owner.EndsWith('-'))
        {
            return (null, null);
        }
        if (!RepoNameRegex().IsMatch(name) || name is "." or "..")
        {
            return (null, null);
        }
        return (owner, name);
    }

    /// <summary>The rules of the <c>executable</c> field: a safe relative path ending with <c>.exe</c>.</summary>
    public static bool IsValidExecutablePath(string path)
    {
        if (path.Length is < 1 or > 200 || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or ".." || !PathSegmentRegex().IsMatch(segment)
                || segment.EndsWith('.') || segment.EndsWith(' '))
            {
                return false;
            }
        }
        return true;
    }

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool HasDuplicateKeys(JsonElement obj)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in obj.EnumerateObject())
        {
            if (!names.Add(p.Name))
            {
                return true;
            }
        }
        return false;
    }
}

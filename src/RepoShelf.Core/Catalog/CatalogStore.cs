// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using RepoShelf.Core.Net;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.Catalog;

public enum CatalogRefreshOutcome
{
    Updated,
    AlreadyCurrent,
    BadSignature,
    Invalid,
    Rollback,
    Expired,
    FromTheFuture,
    UnsupportedVersion,
    NetworkError,
}

public sealed record CatalogRefreshResult(CatalogRefreshOutcome Outcome, string? Detail = null);

/// <summary>
/// Keeps the accepted catalog: the one built into the app, or a newer one downloaded from the catalog repository.
/// A catalog is only accepted with a valid signature by a built-in key; the serial never goes back, and an expired
/// catalog is never accepted from the network (so an old, replayed catalog cannot replace a newer one).
/// </summary>
public sealed class CatalogStore
{
    public static readonly Uri DefaultCatalogUrl = new("https://raw.githubusercontent.com/X1wer/reposhelf-windows-catalog/main/dist/v1/catalog.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _dir;
    private readonly IReadOnlyList<TrustedKey> _keys;
    private readonly Func<DateTimeOffset> _clock;
    private readonly byte[]? _bundledCatalog;
    private readonly byte[]? _bundledSignature;
    private readonly object _lock = new();

    public CatalogStore(string dataDir, IReadOnlyList<TrustedKey>? keys = null, Func<DateTimeOffset>? clock = null,
        byte[]? bundledCatalog = null, byte[]? bundledSignature = null, Uri? catalogUrl = null)
    {
        _dir = Path.Combine(dataDir, "catalog");
        _keys = keys ?? BuiltInKeys.CatalogKeys;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _bundledCatalog = bundledCatalog ?? EmbeddedResources.ReadBytes("catalog/catalog.json");
        _bundledSignature = bundledSignature ?? EmbeddedResources.ReadBytes("catalog/catalog.json.sig");
        CatalogUrl = catalogUrl ?? DefaultCatalogUrl;
    }

    public Uri CatalogUrl { get; }

    public AppCatalog? Current { get; private set; }

    /// <summary>True if <see cref="Current"/> is the catalog built into the app.</summary>
    public bool CurrentIsBundled { get; private set; }

    public DateTimeOffset? LastRefreshAttempt { get; private set; }

    public event EventHandler? Changed;

    private string CatalogPath => Path.Combine(_dir, "catalog.json");

    private string SignaturePath => Path.Combine(_dir, "catalog.json.sig");

    private string StatePath => Path.Combine(_dir, "state.json");

    /// <summary>Loads the stored catalog (re-verified) or the built-in one, whichever has the higher serial.</summary>
    public void Load()
    {
        lock (_lock)
        {
            AppCatalog? stored = null;
            try
            {
                if (File.Exists(CatalogPath) && File.Exists(SignaturePath))
                {
                    stored = VerifyAndParse(File.ReadAllBytes(CatalogPath), File.ReadAllBytes(SignaturePath));
                }
            }
            catch (IOException)
            {
                stored = null;
            }
            var bundled = _bundledCatalog is not null && _bundledSignature is not null
                ? VerifyAndParse(_bundledCatalog, _bundledSignature)
                : null;
            var state = AtomicFile.ReadJson<CatalogState>(StatePath, JsonOptions);
            if (state is not null)
            {
                LastRefreshAttempt = state.LastRefreshAttempt;
            }
            // A stored catalog whose key is no longer trusted fails verification and is dropped here.
            if (stored is not null && (bundled is null || stored.Serial >= bundled.Serial))
            {
                Current = stored;
                CurrentIsBundled = false;
            }
            else
            {
                Current = bundled;
                CurrentIsBundled = bundled is not null;
            }
            HighestSerial = Math.Max(state?.HighestSerial ?? 0, Current?.Serial ?? 0);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The highest serial ever accepted (persisted: rollback protection survives a reinstall of the catalog).</summary>
    public long HighestSerial { get; private set; }

    /// <summary>Checks a downloaded catalog and stores it if it is acceptable.</summary>
    public CatalogRefreshResult Accept(byte[] catalogBytes, byte[] signatureBytes)
    {
        lock (_lock)
        {
            if (DetachedSignature.Verify(catalogBytes, signatureBytes, _keys) is null)
            {
                return new CatalogRefreshResult(CatalogRefreshOutcome.BadSignature);
            }
            var parsed = CatalogParser.Parse(catalogBytes);
            if (parsed is CatalogParseResult.Invalid invalid)
            {
                return invalid.Reason == CatalogInvalidReason.UnsupportedSchemaVersion
                    ? new CatalogRefreshResult(CatalogRefreshOutcome.UnsupportedVersion, invalid.Detail)
                    : new CatalogRefreshResult(CatalogRefreshOutcome.Invalid, $"{invalid.Reason} {invalid.Detail}".Trim());
            }
            var catalog = ((CatalogParseResult.Parsed)parsed).Catalog;
            var now = _clock();
            if (catalog.GeneratedAt > now + TimeSpan.FromHours(24))
            {
                return new CatalogRefreshResult(CatalogRefreshOutcome.FromTheFuture);
            }
            if (catalog.IsExpired(now))
            {
                return new CatalogRefreshResult(CatalogRefreshOutcome.Expired);
            }
            var floor = Math.Max(HighestSerial, Current?.Serial ?? 0);
            if (catalog.Serial < floor)
            {
                return new CatalogRefreshResult(CatalogRefreshOutcome.Rollback, $"{catalog.Serial} < {floor}");
            }
            if (Current is not null && catalog.Serial == Current.Serial)
            {
                return catalog.ContentSha256 == Current.ContentSha256
                    ? new CatalogRefreshResult(CatalogRefreshOutcome.AlreadyCurrent)
                    : new CatalogRefreshResult(CatalogRefreshOutcome.Rollback, "same serial, different content");
            }
            Directory.CreateDirectory(_dir);
            AtomicFile.WriteAllBytes(SignaturePath, signatureBytes);
            AtomicFile.WriteAllBytes(CatalogPath, catalogBytes);
            Current = catalog;
            CurrentIsBundled = false;
            HighestSerial = Math.Max(HighestSerial, catalog.Serial);
            SaveState();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return new CatalogRefreshResult(CatalogRefreshOutcome.Updated);
    }

    /// <summary>Downloads the catalog and its signature from the catalog repository.</summary>
    public async Task<CatalogRefreshResult> RefreshAsync(SecureHttp http, CancellationToken ct)
    {
        LastRefreshAttempt = _clock();
        try
        {
            var catalogBytes = await http.GetBytesAsync(CatalogUrl, CatalogParser.MaxBytes, null, ct).ConfigureAwait(false);
            var sigBytes = await http.GetBytesAsync(new Uri(CatalogUrl + ".sig"), DetachedSignature.MaxBytes, null, ct).ConfigureAwait(false);
            return Accept(catalogBytes, sigBytes);
        }
        catch (Exception e) when (e is HttpFailureException or HttpRequestException or IOException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }
            return new CatalogRefreshResult(CatalogRefreshOutcome.NetworkError, e.Message);
        }
        finally
        {
            lock (_lock)
            {
                SaveState();
            }
        }
    }

    /// <summary>The icon URL of an entry (next to <c>catalog.json</c>).</summary>
    public Uri IconUrl(string catalogId) => new(CatalogUrl, $"icons/{catalogId}.png");

    private AppCatalog? VerifyAndParse(byte[] catalogBytes, byte[] signatureBytes)
    {
        if (DetachedSignature.Verify(catalogBytes, signatureBytes, _keys) is null)
        {
            return null;
        }
        return CatalogParser.Parse(catalogBytes) is CatalogParseResult.Parsed p ? p.Catalog : null;
    }

    private void SaveState()
    {
        try
        {
            AtomicFile.WriteJson(StatePath, new CatalogState
            {
                HighestSerial = HighestSerial,
                LastRefreshAttempt = LastRefreshAttempt,
            }, JsonOptions);
        }
        catch (IOException)
        {
            // Not fatal: the stored catalog itself also carries its serial.
        }
    }

    private sealed class CatalogState
    {
        public long HighestSerial { get; set; }

        public DateTimeOffset? LastRefreshAttempt { get; set; }
    }
}

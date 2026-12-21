// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace RepoShelf.Core.Catalog;

/// <summary>A trusted ECDSA P-256 public key compiled into the app.</summary>
public sealed class TrustedKey
{
    public TrustedKey(string keyId, byte[] subjectPublicKeyInfo)
    {
        KeyId = keyId;
        SubjectPublicKeyInfo = subjectPublicKeyInfo;
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(subjectPublicKeyInfo, out _);
        var parameters = ecdsa.ExportParameters(false);
        if (parameters.Curve.Oid?.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
        {
            throw new CryptographicException("only P-256 keys are trusted");
        }
    }

    public string KeyId { get; }

    public byte[] SubjectPublicKeyInfo { get; }

    public static TrustedKey FromPem(string keyId, string pem)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(pem);
        return new TrustedKey(keyId, ecdsa.ExportSubjectPublicKeyInfo());
    }

    public bool Verify(byte[] data, byte[] derSignature)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(SubjectPublicKeyInfo, out _);
        try
        {
            return ecdsa.VerifyData(data, derSignature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}

/// <summary>
/// Detached signature of a signed file (catalog or release manifest):
/// <c>{"format":1,"signatures":[{"keyId":…,"algorithm":"ecdsa-p256-sha256","value":"&lt;base64 DER&gt;"}]}</c>.
/// </summary>
public static class DetachedSignature
{
    public const int MaxBytes = 16 * 1024;
    public const int MaxSignatures = 8;
    public const string Algorithm = "ecdsa-p256-sha256";

    /// <summary>The key ID of the first valid signature by a trusted key, or <c>null</c>.</summary>
    public static string? Verify(byte[] data, byte[] signatureFile, IEnumerable<TrustedKey> trusted)
    {
        if (signatureFile.Length > MaxBytes)
        {
            return null;
        }
        var keys = trusted.ToDictionary(k => k.KeyId, StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(signatureFile, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number || format.GetInt32() != 1
                || !root.TryGetProperty("signatures", out var sigs) || sigs.ValueKind != JsonValueKind.Array)
            {
                return null;
            }
            foreach (var sig in sigs.EnumerateArray().Take(MaxSignatures))
            {
                if (sig.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                var keyId = sig.TryGetProperty("keyId", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                var alg = sig.TryGetProperty("algorithm", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
                var value = sig.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if (keyId is null || alg != Algorithm || value is null || !keys.TryGetValue(keyId, out var key))
                {
                    continue;
                }
                byte[] der;
                try
                {
                    der = Convert.FromBase64String(value);
                }
                catch (FormatException)
                {
                    continue;
                }
                if (key.Verify(data, der))
                {
                    return keyId;
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
        return null;
    }
}

/// <summary>The public keys compiled into the app (embedded resources <c>Resources/keys/&lt;keyId&gt;.pub</c>).</summary>
public static class BuiltInKeys
{
    public static IReadOnlyList<TrustedKey> CatalogKeys { get; } = Load("catalog-win-2026a");

    public static IReadOnlyList<TrustedKey> ReleaseKeys { get; } = Load("release-win-2026a");

    private static List<TrustedKey> Load(params string[] keyIds)
    {
        var list = new List<TrustedKey>();
        foreach (var keyId in keyIds)
        {
            var pem = EmbeddedResources.ReadText($"keys/{keyId}.pub")
                ?? throw new InvalidOperationException($"missing built-in key {keyId}");
            list.Add(TrustedKey.FromPem(keyId, pem));
        }
        return list;
    }
}

public static class EmbeddedResources
{
    private static readonly Assembly Assembly = typeof(EmbeddedResources).Assembly;

    /// <summary>Path relative to the Resources folder, with '/' separators.</summary>
    public static byte[]? ReadBytes(string relativePath)
    {
        var name = "RepoShelf.Core.Resources." + relativePath.Replace('/', '.');
        using var stream = Assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            return null;
        }
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public static string? ReadText(string relativePath)
    {
        var bytes = ReadBytes(relativePath);
        return bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes);
    }
}

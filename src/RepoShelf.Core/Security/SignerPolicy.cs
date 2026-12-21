// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using RepoShelf.Core.Catalog;

namespace RepoShelf.Core.Security;

public enum SignerKind
{
    Unsigned,
    /// <summary>Publicly trusted certificate: identified by Common Name and Organization (survives renewal).</summary>
    Publisher,
    /// <summary>Certificate Windows does not trust: identified by its exact SHA-256 fingerprint.</summary>
    Certificate,
}

/// <summary>The signer recorded at the first installation (trust on first use) and enforced for updates.</summary>
public sealed record SignerIdentity(SignerKind Kind, string? CommonName, string? Organization, string? CertSha256)
{
    public static SignerIdentity Unsigned { get; } = new(SignerKind.Unsigned, null, null, null);

    public static SignerIdentity From(SignatureInfo info) => info.Status switch
    {
        SignatureStatus.Trusted => new SignerIdentity(SignerKind.Publisher, info.CommonName, info.Organization, info.CertSha256),
        SignatureStatus.UntrustedRoot => new SignerIdentity(SignerKind.Certificate, info.CommonName, info.Organization, info.CertSha256),
        _ => Unsigned,
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public string Display => Kind switch
    {
        SignerKind.Unsigned => "-",
        _ => Organization is not null && Organization != CommonName ? $"{CommonName} ({Organization})" : CommonName ?? CertSha256 ?? "?",
    };
}

public enum SignerVerdict
{
    /// <summary>Allowed.</summary>
    Ok,
    /// <summary>Allowed, but worth telling the user (unsigned, signer recorded for the first time, newly signed).</summary>
    OkWithNote,
    /// <summary>Never installed: broken signature, different signer, or the catalog's expectation not met.</summary>
    Block,
}

public enum SignerReason
{
    None,
    Unsigned,
    FirstSigner,
    NowSigned,
    CertificateRenewed,
    BrokenSignature,
    CatalogMismatch,
    SignerChanged,
    SignatureRemoved,
}

public sealed record SignerDecision(SignerVerdict Verdict, SignerReason Reason, SignerIdentity NewIdentity);

/// <summary>
/// Level 2 of the signature check: is the signer the expected one? (Level 3, whether the publisher is trustworthy,
/// cannot be proven cryptographically and is never claimed.)
/// </summary>
public static class SignerPolicy
{
    public static SignerDecision Decide(SignatureInfo signature, CatalogApp? catalog, SignerIdentity? recorded)
    {
        var identity = SignerIdentity.From(signature);
        if (signature.Status == SignatureStatus.Invalid)
        {
            return new SignerDecision(SignerVerdict.Block, SignerReason.BrokenSignature, identity);
        }
        if (catalog is not null && catalog.HasSignerExpectation && !MatchesCatalog(signature, catalog))
        {
            return new SignerDecision(SignerVerdict.Block, SignerReason.CatalogMismatch, identity);
        }
        if (recorded is null)
        {
            return signature.Status == SignatureStatus.Unsigned
                ? new SignerDecision(SignerVerdict.OkWithNote, SignerReason.Unsigned, identity)
                : new SignerDecision(SignerVerdict.Ok, SignerReason.FirstSigner, identity);
        }
        switch (recorded.Kind)
        {
            case SignerKind.Unsigned:
                return signature.Status == SignatureStatus.Unsigned
                    ? new SignerDecision(SignerVerdict.OkWithNote, SignerReason.Unsigned, identity)
                    : new SignerDecision(SignerVerdict.OkWithNote, SignerReason.NowSigned, identity);
            case SignerKind.Publisher:
                if (signature.Status == SignatureStatus.Unsigned)
                {
                    return new SignerDecision(SignerVerdict.Block, SignerReason.SignatureRemoved, identity);
                }
                if (signature.Status == SignatureStatus.Trusted
                    && string.Equals(signature.CommonName, recorded.CommonName, StringComparison.Ordinal)
                    && string.Equals(signature.Organization, recorded.Organization, StringComparison.Ordinal))
                {
                    return signature.CertSha256 == recorded.CertSha256
                        ? new SignerDecision(SignerVerdict.Ok, SignerReason.None, identity)
                        : new SignerDecision(SignerVerdict.OkWithNote, SignerReason.CertificateRenewed, identity);
                }
                return new SignerDecision(SignerVerdict.Block, SignerReason.SignerChanged, identity);
            default:
                if (signature.Status == SignatureStatus.Unsigned)
                {
                    return new SignerDecision(SignerVerdict.Block, SignerReason.SignatureRemoved, identity);
                }
                return signature.CertSha256 is not null && signature.CertSha256 == recorded.CertSha256
                    ? new SignerDecision(SignerVerdict.Ok, SignerReason.None, recorded)
                    : new SignerDecision(SignerVerdict.Block, SignerReason.SignerChanged, identity);
        }
    }

    public static bool MatchesCatalog(SignatureInfo signature, CatalogApp catalog)
    {
        if (!signature.IsSigned)
        {
            return false;
        }
        if (signature.CertSha256 is not null && catalog.SigningCertSha256.Contains(signature.CertSha256))
        {
            return true;
        }
        return signature.Status == SignatureStatus.Trusted && catalog.Signers.Any(s =>
            string.Equals(s.Cn, signature.CommonName, StringComparison.Ordinal)
            && (s.O is null || string.Equals(s.O, signature.Organization, StringComparison.Ordinal)));
    }
}

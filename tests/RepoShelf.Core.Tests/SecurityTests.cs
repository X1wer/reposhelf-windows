// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using RepoShelf.Core.Catalog;
using RepoShelf.Core.Platform;
using RepoShelf.Core.Security;

namespace RepoShelf.Core.Tests;

public class AuthenticodeTests
{
    /// <summary>A program with an embedded Microsoft signature (the .NET host running these tests).</summary>
    private static string SignedFile => Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", "..", "dotnet.exe");

    [Fact]
    public void SignedProgramIsTrusted()
    {
        var info = Authenticode.Verify(Path.GetFullPath(SignedFile));
        Assert.Equal(SignatureStatus.Trusted, info.Status);
        Assert.Equal("Microsoft Corporation", info.Organization);
        Assert.Equal(64, info.CertSha256!.Length);
    }

    [Fact]
    public void TamperedProgramIsInvalid()
    {
        using var dir = new TempDir();
        var copy = Path.Combine(dir.Path, "tampered.exe");
        File.Copy(Path.GetFullPath(SignedFile), copy);
        var bytes = File.ReadAllBytes(copy);
        bytes[bytes.Length / 3] ^= 0xFF;
        File.WriteAllBytes(copy, bytes);
        Assert.Equal(SignatureStatus.Invalid, Authenticode.Verify(copy).Status);
    }

    [Fact]
    public void PlainFileIsUnsigned()
    {
        using var dir = new TempDir();
        var f = Path.Combine(dir.Path, "plain.exe");
        File.WriteAllText(f, "MZ not really a program");
        Assert.Equal(SignatureStatus.Unsigned, Authenticode.Verify(f).Status);
    }
}

public class SignerPolicyTests
{
    private static SignatureInfo Trusted(string cn, string o, string sha = "aa") => new(SignatureStatus.Trusted, cn, o, sha.PadRight(64, '0'), null, true, 0);

    private static SignatureInfo Untrusted(string sha) => new(SignatureStatus.UntrustedRoot, "Self", null, sha.PadRight(64, '0'), null, true, 0);

    private static readonly SignatureInfo Unsigned = SignatureInfo.NotSigned;
    private static readonly SignatureInfo Broken = new(SignatureStatus.Invalid, "X", "X", null, null, true, -1);

    private static CatalogApp Npp() => Assert.IsType<CatalogParseResult.Parsed>(CatalogParser.Parse(CatalogJson.Simple(1, CatalogJson.NotepadEntry))).Catalog.Apps[0];

    [Fact]
    public void FirstInstallRecordsTheSigner()
    {
        var d = SignerPolicy.Decide(Trusted("A", "A"), null, null);
        Assert.Equal((SignerVerdict.Ok, SignerKind.Publisher), (d.Verdict, d.NewIdentity.Kind));
        Assert.Equal(SignerVerdict.OkWithNote, SignerPolicy.Decide(Unsigned, null, null).Verdict);
        Assert.Equal(SignerKind.Certificate, SignerPolicy.Decide(Untrusted("bb"), null, null).NewIdentity.Kind);
    }

    [Fact]
    public void BrokenSignatureIsAlwaysBlocked() => Assert.Equal(SignerVerdict.Block, SignerPolicy.Decide(Broken, null, null).Verdict);

    [Fact]
    public void CatalogExpectationIsEnforced()
    {
        Assert.Equal(SignerVerdict.Ok, SignerPolicy.Decide(Trusted("NOTEPAD++", "NOTEPAD++"), Npp(), null).Verdict);
        Assert.Equal(SignerReason.CatalogMismatch, SignerPolicy.Decide(Trusted("NOTEPAD", "NOTEPAD++"), Npp(), null).Reason);
        Assert.Equal(SignerReason.CatalogMismatch, SignerPolicy.Decide(Unsigned, Npp(), null).Reason);
        // A self-signed certificate with the right name does not satisfy a publisher expectation.
        Assert.Equal(SignerReason.CatalogMismatch, SignerPolicy.Decide(Untrusted("cc") with { CommonName = "NOTEPAD++", Organization = "NOTEPAD++" }, Npp(), null).Reason);
    }

    [Fact]
    public void PublisherSurvivesCertificateRenewalButNotAChange()
    {
        var recorded = SignerIdentity.From(Trusted("A", "Org", "11"));
        Assert.Equal(SignerVerdict.Ok, SignerPolicy.Decide(Trusted("A", "Org", "11"), null, recorded).Verdict);
        Assert.Equal(SignerReason.CertificateRenewed, SignerPolicy.Decide(Trusted("A", "Org", "22"), null, recorded).Reason);
        Assert.Equal(SignerReason.SignerChanged, SignerPolicy.Decide(Trusted("B", "Org"), null, recorded).Reason);
        Assert.Equal(SignerReason.SignerChanged, SignerPolicy.Decide(Untrusted("11"), null, recorded).Reason);
        Assert.Equal(SignerReason.SignatureRemoved, SignerPolicy.Decide(Unsigned, null, recorded).Reason);
    }

    [Fact]
    public void SelfSignedIsPinnedByFingerprint()
    {
        var recorded = SignerIdentity.From(Untrusted("55"));
        Assert.Equal(SignerVerdict.Ok, SignerPolicy.Decide(Untrusted("55"), null, recorded).Verdict);
        Assert.Equal(SignerVerdict.Block, SignerPolicy.Decide(Untrusted("66"), null, recorded).Verdict);
        Assert.Equal(SignerVerdict.Block, SignerPolicy.Decide(Unsigned, null, recorded).Verdict);
    }

    [Fact]
    public void PreviouslyUnsignedMayBecomeSigned()
    {
        Assert.Equal(SignerReason.NowSigned, SignerPolicy.Decide(Trusted("A", "A"), null, SignerIdentity.Unsigned).Reason);
        Assert.Equal(SignerReason.Unsigned, SignerPolicy.Decide(Unsigned, null, SignerIdentity.Unsigned).Reason);
    }
}

public class NotificationLinkTests
{
    [Theory]
    [InlineData("reposhelf-windows:updates", "updates", null)]
    [InlineData("reposhelf-windows:app/notepad-plus-plus", "app", "notepad-plus-plus")]
    [InlineData("REPOSHELF-WINDOWS://app/gh.owner.repo", "app", "gh.owner.repo")]
    public void Valid(string uri, string page, string? key) => Assert.Equal((page, key), Notifications.ParseLink(uri)!.Value);

    [Theory]
    [InlineData("reposhelf-windows:install/x")]
    [InlineData("reposhelf-windows:app/../x")]
    [InlineData("reposhelf-windows:app/X Y")]
    [InlineData("https://evil/app/x")]
    [InlineData(null)]
    public void EverythingElseIsIgnored(string? uri) => Assert.Null(Notifications.ParseLink(uri));
}

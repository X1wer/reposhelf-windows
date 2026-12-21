// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace RepoShelf.Core.Security;

public enum SignatureStatus
{
    /// <summary>The file has no Authenticode signature.</summary>
    Unsigned,
    /// <summary>Valid signature, chain to a root trusted by Windows.</summary>
    Trusted,
    /// <summary>The signature itself is valid, but Windows does not trust the issuer (for example a self-signed certificate).</summary>
    UntrustedRoot,
    /// <summary>The file was modified after signing, or the certificate is revoked, expired or explicitly distrusted.</summary>
    Invalid,
}

/// <summary>The result of checking a file's Authenticode signature (level 1: technical validity).</summary>
public sealed record SignatureInfo(
    SignatureStatus Status,
    string? CommonName,
    string? Organization,
    string? CertSha256,
    string? Subject,
    bool RevocationChecked,
    int ErrorCode)
{
    public static SignatureInfo NotSigned { get; } = new(SignatureStatus.Unsigned, null, null, null, null, false, 0);

    public bool IsSigned => Status is SignatureStatus.Trusted or SignatureStatus.UntrustedRoot;
}

/// <summary>Authenticode verification with WinVerifyTrust (EXE, DLL, MSI, MSIX).</summary>
public static partial class Authenticode
{
    private const uint WTD_UI_NONE = 2;
    private const uint WTD_REVOKE_NONE = 0;
    private const uint WTD_REVOKE_WHOLECHAIN = 1;
    private const uint WTD_CHOICE_FILE = 1;
    private const uint WTD_STATEACTION_VERIFY = 1;
    private const uint WTD_STATEACTION_CLOSE = 2;
    private const uint WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT = 0x80;
    private const uint WTD_CACHE_ONLY_URL_RETRIEVAL = 0x1000;
    private const uint WTD_DISABLE_MD2_MD4 = 0x2000;

    private const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100);
    private const int TRUST_E_SUBJECT_FORM_UNKNOWN = unchecked((int)0x800B0003);
    private const int TRUST_E_PROVIDER_UNKNOWN = unchecked((int)0x800B0001);
    private const int CERT_E_UNTRUSTEDROOT = unchecked((int)0x800B0109);
    private const int CERT_E_CHAINING = unchecked((int)0x800B010A);
    private const int CERT_E_REVOCATION_FAILURE = unchecked((int)0x800B010E);
    private const int CRYPT_E_REVOCATION_OFFLINE = unchecked((int)0x80092013);
    private const int CRYPT_E_NO_REVOCATION_CHECK = unchecked((int)0x80092012);
    private const int CRYPT_E_FILE_ERROR = unchecked((int)0x80092003);

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WintrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [LibraryImport("wintrust.dll")]
    private static partial int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, IntPtr pWVTData);

    /// <summary>Checks the signature of a file. Never throws for unsigned or broken files.</summary>
    public static SignatureInfo Verify(string path)
    {
        var (code, revocationChecked) = (RunWinVerifyTrust(path, revocation: true), true);
        if (code is CERT_E_REVOCATION_FAILURE or CRYPT_E_REVOCATION_OFFLINE or CRYPT_E_NO_REVOCATION_CHECK)
        {
            // Offline: the certificate's revocation status cannot be fetched; check everything else.
            (code, revocationChecked) = (RunWinVerifyTrust(path, revocation: false), false);
        }
        if (code is TRUST_E_NOSIGNATURE or TRUST_E_SUBJECT_FORM_UNKNOWN or TRUST_E_PROVIDER_UNKNOWN or CRYPT_E_FILE_ERROR)
        {
            return SignatureInfo.NotSigned with { ErrorCode = code };
        }
        var cert = SignerCertificate(path);
        var status = code switch
        {
            0 => SignatureStatus.Trusted,
            CERT_E_UNTRUSTEDROOT or CERT_E_CHAINING => SignatureStatus.UntrustedRoot,
            _ => SignatureStatus.Invalid,
        };
        if (cert is null && status != SignatureStatus.Invalid)
        {
            // A signature we cannot read the certificate of is treated as broken, never as trusted.
            status = SignatureStatus.Invalid;
        }
        using (cert)
        {
            return Describe(cert, status, revocationChecked, code);
        }
    }

    internal static SignatureInfo Describe(X509Certificate2? cert, SignatureStatus status, bool revocationChecked, int code)
    {
        string? cn = null, o = null, sha = null, subject = null;
        if (cert is not null)
        {
            subject = cert.Subject;
            sha = Convert.ToHexStringLower(SHA256.HashData(cert.RawData));
            foreach (var rdn in cert.SubjectName.EnumerateRelativeDistinguishedNames())
            {
                var oid = rdn.GetSingleElementType().Value;
                if (oid == "2.5.4.3")
                {
                    cn ??= rdn.GetSingleElementValue();
                }
                else if (oid == "2.5.4.10")
                {
                    o ??= rdn.GetSingleElementValue();
                }
            }
        }
        return new SignatureInfo(status, cn, o, sha, subject, revocationChecked, code);
    }

    private static int RunWinVerifyTrust(string path, bool revocation)
    {
        var pathPtr = Marshal.StringToCoTaskMemUni(path);
        var fileInfo = new WintrustFileInfo
        {
            cbStruct = (uint)Marshal.SizeOf<WintrustFileInfo>(),
            pcwszFilePath = pathPtr,
        };
        var filePtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WintrustFileInfo>());
        var dataPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WintrustData>());
        try
        {
            Marshal.StructureToPtr(fileInfo, filePtr, false);
            var data = new WintrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WintrustData>(),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = revocation ? WTD_REVOKE_WHOLECHAIN : WTD_REVOKE_NONE,
                dwUnionChoice = WTD_CHOICE_FILE,
                pFile = filePtr,
                dwStateAction = WTD_STATEACTION_VERIFY,
                dwProvFlags = WTD_DISABLE_MD2_MD4 | (revocation ? WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT : WTD_CACHE_ONLY_URL_RETRIEVAL),
            };
            Marshal.StructureToPtr(data, dataPtr, false);
            var guid = GenericVerifyV2;
            var result = WinVerifyTrust(new IntPtr(-1), ref guid, dataPtr);
            // Release the state data.
            data = Marshal.PtrToStructure<WintrustData>(dataPtr);
            data.dwStateAction = WTD_STATEACTION_CLOSE;
            Marshal.StructureToPtr(data, dataPtr, true);
            WinVerifyTrust(new IntPtr(-1), ref guid, dataPtr);
            return result;
        }
        finally
        {
            Marshal.FreeCoTaskMem(dataPtr);
            Marshal.FreeCoTaskMem(filePtr);
            Marshal.FreeCoTaskMem(pathPtr);
        }
    }

    /// <summary>The signing certificate of the primary signature (not verified here; see <see cref="Verify"/>).</summary>
    private static X509Certificate2? SignerCertificate(string path)
    {
        if (IsMsixPackage(path))
        {
            return MsixSignerCertificate(path);
        }
        try
        {
#pragma warning disable SYSLIB0057 // reading the embedded signer certificate of a signed file has no replacement API
            using var c = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return new X509Certificate2(c);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static bool IsMsixPackage(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".msix" or ".appx" or ".msixbundle" or ".appxbundle";
    }

    /// <summary>MSIX/APPX: the signature is the <c>AppxSignature.p7x</c> entry ("PKCX" + PKCS #7).</summary>
    private static X509Certificate2? MsixSignerCertificate(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry("AppxSignature.p7x");
            if (entry is null || entry.Length is < 8 or > 1024 * 1024)
            {
                return null;
            }
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            var bytes = ms.ToArray();
            if (bytes[0] != 'P' || bytes[1] != 'K' || bytes[2] != 'C' || bytes[3] != 'X')
            {
                return null;
            }
            var cms = new SignedCms();
            cms.Decode(bytes.AsSpan(4));
            return cms.SignerInfos.Count > 0 && cms.SignerInfos[0].Certificate is X509Certificate2 cert
                ? new X509Certificate2(cert)
                : null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or CryptographicException)
        {
            return null;
        }
    }
}

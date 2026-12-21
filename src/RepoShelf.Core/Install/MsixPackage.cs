// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO.Compression;
using System.Xml;
using Windows.Management.Deployment;

namespace RepoShelf.Core.Install;

public sealed record MsixInfo(string Name, string Publisher, string Version, string? Architecture, bool IsBundle, string? DisplayName);

/// <summary>
/// MSIX/APPX packages, installed for the current user with Windows' own package manager: no administrator rights and
/// no Windows window. Windows itself refuses a package whose certificate it does not trust; RepoShelf never adds
/// certificates to the trusted stores.
/// </summary>
public static class MsixPackage
{
    public static MsixInfo Read(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var bundle = zip.GetEntry("AppxMetadata/AppxBundleManifest.xml");
            var manifest = bundle ?? zip.GetEntry("AppxManifest.xml") ?? throw new PackageException("The package has no manifest.");
            if (manifest.Length > 4 * 1024 * 1024)
            {
                throw new PackageException("The package manifest is too large.");
            }
            using var stream = manifest.Open();
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024 };
            using var reader = XmlReader.Create(stream, settings);
            var doc = new XmlDocument { XmlResolver = null };
            doc.Load(reader);
            var identity = doc.GetElementsByTagName("Identity").OfType<XmlElement>().FirstOrDefault()
                ?? throw new PackageException("The package has no identity.");
            var name = identity.GetAttribute("Name");
            var publisher = identity.GetAttribute("Publisher");
            var version = identity.GetAttribute("Version");
            if (name.Length == 0 || publisher.Length == 0 || version.Length == 0)
            {
                throw new PackageException("The package identity is incomplete.");
            }
            var arch = identity.GetAttribute("ProcessorArchitecture");
            var display = doc.GetElementsByTagName("DisplayName").OfType<XmlElement>().FirstOrDefault()?.InnerText;
            return new MsixInfo(name, publisher, version, arch.Length == 0 ? null : arch, bundle is not null,
                display is null || display.StartsWith("ms-resource:", StringComparison.Ordinal) ? null : Util.TextSafety.Sanitize(display, 200));
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or IOException)
        {
            throw new PackageException("The package is damaged.");
        }
    }

    public static async Task InstallAsync(string path, IProgress<double>? progress, CancellationToken ct)
    {
        var manager = new PackageManager();
        var options = new AddPackageOptions
        {
            ForceAppShutdown = true,
            ForceUpdateFromAnyVersion = false,
        };
        var operation = manager.AddPackageByUriAsync(new Uri(path), options);
        operation.Progress = (_, p) => progress?.Report(p.percentage / 100.0);
        using var registration = ct.Register(() => operation.Cancel());
        var result = await operation;
        if (result.ExtendedErrorCode is Exception error)
        {
            throw new PackageException(Describe(error.HResult, result.ErrorText));
        }
    }

    /// <summary>The installed version for the current user, or <c>null</c>.</summary>
    public static string? InstalledVersion(string name, string publisher)
    {
        var manager = new PackageManager();
        var package = manager.FindPackagesForUser(string.Empty, name, publisher).FirstOrDefault();
        if (package is null)
        {
            return null;
        }
        var v = package.Id.Version;
        return $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
    }

    public static async Task UninstallAsync(string name, string publisher)
    {
        var manager = new PackageManager();
        foreach (var package in manager.FindPackagesForUser(string.Empty, name, publisher))
        {
            var result = await manager.RemovePackageAsync(package.Id.FullName);
            if (result.ExtendedErrorCode is Exception error)
            {
                throw new PackageException(Describe(error.HResult, result.ErrorText));
            }
        }
    }

    private static string Describe(int hr, string? text) => unchecked((uint)hr) switch
    {
        0x800B0109 => "Windows does not trust the package's certificate, so it refuses to install it.",
        0x80073CFB => "A different package with the same name is already installed.",
        0x80073CF3 => "The package or one of the packages it needs could not be installed.",
        0x80073CFF => "Installing apps from outside the Store is turned off on this computer.",
        0x80073D02 => "The app is running and could not be closed.",
        _ => string.IsNullOrWhiteSpace(text) ? $"Windows could not install the package (0x{hr:X8})." : Util.TextSafety.Sanitize(text, 500),
    };
}
